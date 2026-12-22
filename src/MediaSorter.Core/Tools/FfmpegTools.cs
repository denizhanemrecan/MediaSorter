using System.Globalization;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Tools;

public sealed record GrayImage(byte[] Pixels, int Width, int Height, bool HasErrors);

public sealed partial class FfmpegTools
{
    public string Ffmpeg { get; }
    public string Ffprobe { get; }

    private FfmpegTools(string ffmpeg, string ffprobe)
    {
        Ffmpeg = ffmpeg;
        Ffprobe = ffprobe;
    }

    public static string InstallCommand =>
        OperatingSystem.IsWindows() ? "winget install Gyan.FFmpeg"
        : OperatingSystem.IsMacOS() ? "brew install ffmpeg"
        : "sudo apt install ffmpeg";

    public static FfmpegTools? Locate(string? configuredDirectory = null)
    {
        foreach (var dir in CandidateDirectories(configuredDirectory))
        {
            var ffmpeg = Path.Combine(dir, ExeName("ffmpeg"));
            var ffprobe = Path.Combine(dir, ExeName("ffprobe"));
            if (File.Exists(ffmpeg) && File.Exists(ffprobe))
                return new FfmpegTools(ffmpeg, ffprobe);
        }
        return null;
    }

    public Task<ProcessResult> RunFfmpegAsync(IEnumerable<string> args, CancellationToken ct, byte[]? stdin = null, bool binaryStdout = false) =>
        ProcessRunner.RunAsync(Ffmpeg, ["-hide_banner", "-nostdin", .. args], stdin, ct, binaryStdout);

    public async Task<HealthReport> ProbeAsync(string path, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(Ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path], null, ct).ConfigureAwait(false);
        if (r.ExitCode != 0)
            return HealthReport.Broken(FirstLine(r.StdErr, "ffprobe failed"));
        if (!double.TryParse(r.StdOut.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || duration <= 0)
            return HealthReport.Broken("no playable duration");

        var decode = await RunFfmpegAsync(["-v", "error", "-skip_frame", "nokey", "-i", path, "-map", "0:v:0?", "-f", "null", "-"], ct).ConfigureAwait(false);
        var errors = decode.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Contains("non monotonically increasing dts", StringComparison.Ordinal))
            .ToArray();
        return errors.Length == 0 ? HealthReport.Ok : HealthReport.Broken($"corrupt video data: {errors[0]}");
    }

    public async Task<IReadOnlyList<string>> DecodeImageErrorsAsync(string path, CancellationToken ct, bool ignoreTruncation = false, string? format = null)
    {
        List<string> args = ["-v", "error", "-noautorotate", "-f", "image2", "-pattern_type", "none"];
        if (format is not null && DecoderByFormat.TryGetValue(format, out var decoder))
            args.AddRange(["-c:v", decoder]);
        args.AddRange(["-i", path, "-frames:v", "1", "-f", "null", "-"]);
        var r = await RunFfmpegAsync([.. args], ct).ConfigureAwait(false);
        return r.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !IsHarmlessImageError(l))
            .Where(l => !ignoreTruncation || !l.Contains("overread", StringComparison.Ordinal))
            .ToList();
    }

    public async Task<GrayImage?> DecodeGrayAsync(string path, string format, int side, CancellationToken ct)
    {
        var scale = $"showinfo,scale={side}:{side}:flags=area,format=gray";
        foreach (var input in ImageInputs(path, format, scale))
        {
            var r = await ProcessRunner.RunAsync(Ffmpeg, ["-hide_banner", "-nostdin", "-v", "level+info", .. input, "-frames:v", "1", "-f", "rawvideo", "-"],
                null, ct, binaryStdout: true).ConfigureAwait(false);
            var size = ShowInfoSizePattern().Match(r.StdErr);
            if (r.StdOutBytes?.Length == side * side && size.Success)
                return new GrayImage(r.StdOutBytes, int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture), HasImageErrors(r.StdErr));
        }
        return null;
    }

    public async Task<byte[]?> DecodeJpegLumaAsync(string path, int left, int top, int width, int height, CancellationToken ct)
    {
        var r = await RunFfmpegAsync(["-v", "error", "-noautorotate", "-f", "image2", "-pattern_type", "none", "-c:v", "mjpeg", "-i", path,
            "-vf", $"extractplanes=y,crop={width}:{height}:{left}:{top}", "-frames:v", "1", "-f", "rawvideo", "-"], ct, binaryStdout: true).ConfigureAwait(false);
        return r.StdOutBytes is { } luma && luma.Length == width * height ? luma : null;
    }

    public async Task<string?> HashPixelsAsync(string path, string format, CancellationToken ct)
    {
        foreach (var input in ImageInputs(path, format, "format=rgba64le"))
        {
            var r = await RunFfmpegAsync(["-v", "level+info", .. input, "-sws_flags", "accurate_rnd+full_chroma_int+bitexact", "-frames:v", "1", "-f", "hash", "-hash", "sha256", "-"], ct).ConfigureAwait(false);
            if (r.ExitCode != 0 || !r.StdOut.StartsWith("SHA256=", StringComparison.Ordinal))
                continue;
            if (HasImageErrors(r.StdErr))
                return null;
            var colorProfiles = ColorProfilePattern().Matches(r.StdErr).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);
            return $"{r.StdOut.Trim()} icc={string.Join(',', colorProfiles)}";
        }
        return null;
    }

    public async Task<byte[]?> RenderPreviewAsync(string path, string format, int width, CancellationToken ct)
    {
        foreach (var input in ImageInputs(path, format, $"scale='min({width},iw)':-1"))
        {
            var r = await RunFfmpegAsync(["-v", "error", .. input, "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "-"], ct, binaryStdout: true).ConfigureAwait(false);
            if (r.StdOutBytes is { Length: > 0 } png)
                return png;
        }
        return null;
    }

    private static IEnumerable<string[]> ImageInputs(string path, string format, string filter)
    {
        if (DecoderByFormat.TryGetValue(format, out var decoder))
        {
            yield return ["-f", "image2", "-pattern_type", "none", "-c:v", decoder, "-i", path, "-vf", filter];
        }
        else if (format is "HEIC" or "AVIF")
        {
            yield return ["-i", path, "-filter_complex", $"[0:g:0]{filter}"];
            yield return ["-i", path, "-vf", filter];
        }
    }

    private static bool HasImageErrors(string log) =>
        log.Split('\n').Any(l => (l.Contains("[error]", StringComparison.Ordinal) || l.Contains("[fatal]", StringComparison.Ordinal)) && !IsHarmlessImageError(l));

    [GeneratedRegex(@"ICC Profile: \((\d+) bytes\)", RegexOptions.IgnoreCase)]
    private static partial Regex ColorProfilePattern();

    [GeneratedRegex(@"showinfo.*\bs:(\d+)x(\d+)")]
    private static partial Regex ShowInfoSizePattern();

    private static bool IsHarmlessImageError(string line) =>
        line.Contains("APP fields", StringComparison.Ordinal)
        || line.Contains("chunk too big", StringComparison.Ordinal);

    private static readonly Dictionary<string, string> DecoderByFormat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JPEG"] = "mjpeg", ["PNG"] = "png", ["GIF"] = "gif", ["WEBP"] = "webp", ["BMP"] = "bmp", ["TIFF"] = "tiff"
    };

    public async Task<HealthReport> VerifyImageAsync(string path, string format, CancellationToken ct)
    {
        var errors = await DecodeImageErrorsAsync(path, ct, format: format).ConfigureAwait(false);
        if (errors.Count == 0)
            return HealthReport.Ok;
        if (errors.Any(e => e.Contains("Picture size", StringComparison.Ordinal) && e.Contains("is invalid", StringComparison.Ordinal))
            && !errors.Any(e => e.Contains("overread", StringComparison.Ordinal)))
            return HealthReport.Ok;
        bool truncated = errors.Any(e => e.Contains("overread", StringComparison.Ordinal) || e.Contains("EOF", StringComparison.Ordinal));
        return HealthReport.Broken(truncated ? "image data ends early (truncated)" : "corrupt image data (decoder errors)");
    }

    public async Task<int> CountVideoFramesAsync(string path, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(Ffprobe,
            ["-v", "error", "-select_streams", "v:0", "-count_frames", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path], null, ct).ConfigureAwait(false);
        return int.TryParse(r.StdOut.Trim().TrimEnd(','), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static string FirstLine(string text, string fallback)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(line) ? fallback : line;
    }

    private static string ExeName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static readonly string[] UnixInstallDirectories = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/snap/bin"];

    private static IEnumerable<string> CandidateDirectories(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            yield return configured;
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg");

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return dir.Trim('"');

        if (!OperatingSystem.IsWindows())
        {
            foreach (var dir in UnixInstallDirectories)
                yield return dir;
            yield break;
        }

        var wingetPackages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (System.IO.Directory.Exists(wingetPackages))
        {
            foreach (var pkg in System.IO.Directory.EnumerateDirectories(wingetPackages, "*FFmpeg*"))
            foreach (var bin in System.IO.Directory.EnumerateDirectories(pkg, "bin", SearchOption.AllDirectories))
                yield return bin;
        }
        yield return @"C:\ffmpeg\bin";
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin");
    }
}
