using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;

namespace MediaSorter.Core.Tools;

public sealed record GrayImage(byte[] Pixels, int Width, int Height, bool HasErrors);

public sealed partial class FfmpegTools
{
    private const double PreviewSeconds = 1;
    private static readonly TimeSpan LongestFrameDecode = TimeSpan.FromMinutes(2);
    private static readonly double[] SampledShares = [0.15, 0.5, 0.85];
    private static readonly string[] TileDecoders = ["[hevc @", "[libdav1d @", "[libaom-av1 @"];

    private sealed record FrameInput(string[] Args, byte[]? Stdin = null);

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

    private async Task<ProcessResult> DecodeFrameAsync(IEnumerable<string> args, CancellationToken ct, byte[]? stdin = null, bool binaryStdout = false)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(LongestFrameDecode);
        try
        {
            return await RunFfmpegAsync(args, limited.Token, stdin, binaryStdout).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProcessResult(-1, string.Empty, string.Empty);
        }
    }

    public async Task<HealthReport> ProbeAsync(string path, CancellationToken ct)
    {
        var r = await ProbeDurationAsync(path, ct).ConfigureAwait(false);
        if (r.ExitCode != 0)
            return HealthReport.Broken(FirstLine(r.StdErr, "ffprobe failed"));
        if (DurationIn(r) is null)
            return HealthReport.Broken("no playable duration");

        var decode = await RunFfmpegAsync(["-v", "error", "-skip_frame", "nokey", "-i", path, "-map", "0:v:0?", "-f", "null", "-"], ct).ConfigureAwait(false);
        var errors = decode.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Contains("non monotonically increasing dts", StringComparison.Ordinal))
            .ToArray();
        return errors.Length == 0 ? HealthReport.Ok : HealthReport.Broken($"corrupt video data: {errors[0]}");
    }

    private Task<ProcessResult> ProbeDurationAsync(string path, CancellationToken ct) =>
        ProcessRunner.RunAsync(Ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path], null, ct);

    private static double? DurationIn(ProcessResult probe) =>
        double.TryParse(probe.StdOut.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) && duration > 0 ? duration : null;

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
        foreach (var input in ImageInputs(path, format, GrayFilter(side)))
            if (await DecodeGrayAsync(new FrameInput(input), side, ct).ConfigureAwait(false) is { } image)
                return image;
        return null;
    }

    public async IAsyncEnumerable<GrayImage> SampleGrayAsync(string path, FileType type, int side, [EnumeratorCancellation] CancellationToken ct)
    {
        double[] moments = [0];
        if (type.Kind == MediaKind.Video)
        {
            var duration = DurationIn(await ProbeDurationAsync(path, ct).ConfigureAwait(false)) ?? 0;
            moments = [.. SampledShares.Select(s => s * duration)];
        }
        foreach (var moment in moments)
            foreach (var input in await FrameInputsAsync(path, type.Format, GrayFilter(side), moment, ct).ConfigureAwait(false))
                if (!(type.IsRaw && input.Stdin is null) && await DecodeGrayAsync(input, side, ct).ConfigureAwait(false) is { } image)
                {
                    yield return image;
                    break;
                }
    }

    public Task<GrayImage?> DecodeJpegGrayAsync(byte[] jpeg, int side, CancellationToken ct) =>
        DecodeGrayAsync(new FrameInput(["-noautorotate", "-f", "image2pipe", "-c:v", "mjpeg", "-i", "pipe:0", "-vf", GrayFilter(side)], jpeg), side, ct);

    private static string GrayFilter(int side) => $"showinfo,scale={side}:{side}:flags=area,format=gray";

    private async Task<GrayImage?> DecodeGrayAsync(FrameInput input, int side, CancellationToken ct)
    {
        var r = await DecodeFrameAsync(["-v", "level+info", .. input.Args, "-frames:v", "1", "-f", "rawvideo", "-"], ct, input.Stdin, binaryStdout: true).ConfigureAwait(false);
        var size = ShowInfoSizePattern().Match(r.StdErr);
        return r.StdOutBytes?.Length == side * side && size.Success
            ? new GrayImage(r.StdOutBytes, int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture), HasImageErrors(r.StdErr))
            : null;
    }

    public async Task<VideoInfo?> ReadVideoInfoAsync(string path, long fileSize, CancellationToken ct)
    {
        const string entries = "format=duration:format_tags:stream=codec_type,codec_name,width,height,avg_frame_rate,bit_rate,duration,nb_read_packets:stream_tags:stream_disposition=attached_pic:stream_side_data=rotation";
        foreach (string[] counting in new string[][] { [], ["-count_packets"] })
        {
            var r = await ProcessRunner.RunAsync(Ffprobe, ["-v", "error", .. counting, "-show_entries", entries, "-of", "json", path], null, ct).ConfigureAwait(false);
            if (r.ExitCode != 0)
                return null;
            if (VideoInfo.Parse(r.StdOut, fileSize) is { } video)
                return video;
        }
        return null;
    }

    private const double LongestKeyFrameGap = 2;
    private static readonly string[] SeeksOnlyToKeyFrames = ["MPEG-PS", "MPEG-TS", "M2TS"];

    public async Task<byte[]> DecodeGrayFramesAsync(string path, string format, double at, double? window, int side, CancellationToken ct)
    {
        string[] amount = window is { } seconds ? ["-t", seconds.ToString("0.###", CultureInfo.InvariantCulture)] : ["-frames:v", "1"];
        double start = SeeksOnlyToKeyFrames.Contains(format) ? Math.Max(0, at - LongestKeyFrameGap) : at;
        var r = await RunFfmpegAsync(["-v", "error", "-threads", "1", "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-map", "0:V:0", "-ss", (at - start).ToString("0.###", CultureInfo.InvariantCulture),
            "-vf", $"scale={side}:{side}:flags=area,format=gray", .. amount, "-f", "rawvideo", "-"], ct, binaryStdout: true).ConfigureAwait(false);
        return r.StdOutBytes ?? [];
    }

    public async Task<string?> HashStreamsAsync(string path, bool isAnimation, CancellationToken ct)
    {
        string[] output = isAnimation
            ? ["-map", "0:V:0", "-vf", "format=rgba", "-f", "framehash"]
            : ["-map", "0:V", "-map", "0:a?", "-map", "0:s?", "-c", "copy", "-f", "streamhash"];
        var r = await RunFfmpegAsync(["-v", "error", "-i", path, .. output, "-hash", "sha256", "-"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 && !HasReadErrors(r.StdErr) && r.StdOut.Length > 0 ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(r.StdOut))) : null;
    }

    private static bool HasReadErrors(string log) =>
        log.Split('\n').Any(l => l.Trim().Length > 0 && !l.Contains("monoton", StringComparison.OrdinalIgnoreCase) && !l.Contains("Error parsing Opus packet header", StringComparison.Ordinal) && !l.Contains("Last message repeated", StringComparison.Ordinal));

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
            var r = await DecodeFrameAsync(["-v", "level+info", .. input, "-sws_flags", "accurate_rnd+full_chroma_int+bitexact", "-frames:v", "1", "-f", "hash", "-hash", "sha256", "-"], ct).ConfigureAwait(false);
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
        foreach (var input in await FrameInputsAsync(path, format, $"scale='min({width},iw)':-1", PreviewSeconds, ct).ConfigureAwait(false))
        {
            var r = await DecodeFrameAsync(["-v", "error", .. input.Args, "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "-"], ct, input.Stdin, binaryStdout: true).ConfigureAwait(false);
            if (r.StdOutBytes is { Length: > 0 } png)
                return png;
        }
        return null;
    }

    public async Task<byte[]?> ReadRgbAsync(string path, string format, string filter, int expectedBytes, CancellationToken ct)
    {
        foreach (var input in await FrameInputsAsync(path, format, filter, PreviewSeconds, ct).ConfigureAwait(false))
        {
            var r = await DecodeFrameAsync(["-v", "error", .. input.Args, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], ct, input.Stdin, binaryStdout: true).ConfigureAwait(false);
            if (r.StdOutBytes?.Length == expectedBytes)
                return r.StdOutBytes;
        }
        return null;
    }

    private static async Task<IReadOnlyList<FrameInput>> FrameInputsAsync(string path, string format, string filter, double seconds, CancellationToken ct)
    {
        if (DecoderByFormat.ContainsKey(format) || format is "HEIC" or "AVIF")
            return ImageInputs(path, format, filter).Select(args => new FrameInput(args)).ToList();
        if (format is not ("RAW" or "CR3"))
            return
            [
                new(["-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-noaccurate_seek", "-i", path, "-map", "0:V:0", "-vf", filter]),
                new(["-i", path, "-map", "0:V:0", "-vf", filter])
            ];
        if (await RawPreview.ReadAsync(path, ct).ConfigureAwait(false) is not { } preview)
            return [new(["-f", "image2", "-pattern_type", "none", "-c:v", "tiff", "-i", path, "-vf", filter])];
        return ImageOrientation.Filter(preview.Orientation) is { } turn
            ? [new(["-noautorotate", "-f", "mjpeg", "-i", "pipe:0", "-vf", $"{turn},{filter}"], preview.Jpeg)]
            : [new(["-f", "mjpeg", "-i", "pipe:0", "-vf", filter], preview.Jpeg)];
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
        else
        {
            yield return ["-i", path, "-map", "0:V:0", "-vf", filter];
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
        ["JPEG"] = "mjpeg", ["PNG"] = "png", ["GIF"] = "gif", ["WEBP"] = "webp", ["BMP"] = "bmp", ["TIFF"] = "tiff", ["JXL"] = "libjxl"
    };

    public async Task<HealthReport> VerifyImageAsync(string path, string format, CancellationToken ct)
    {
        if (format is "HEIC" or "AVIF")
            return await VerifyTilesAsync(path, ct).ConfigureAwait(false);
        var errors = await DecodeImageErrorsAsync(path, ct, format: format).ConfigureAwait(false);
        if (errors.Count == 0)
            return HealthReport.Ok;
        if (errors.Any(e => e.Contains("Picture size", StringComparison.Ordinal) && e.Contains("is invalid", StringComparison.Ordinal))
            && !errors.Any(e => e.Contains("overread", StringComparison.Ordinal)))
            return HealthReport.Ok;
        bool truncated = errors.Any(e => e.Contains("overread", StringComparison.Ordinal) || e.Contains("EOF", StringComparison.Ordinal));
        return HealthReport.Broken(truncated ? "image data ends early (truncated)" : "corrupt image data (decoder errors)");
    }

    private async Task<HealthReport> VerifyTilesAsync(string path, CancellationToken ct)
    {
        var r = await RunFfmpegAsync(["-v", "error", "-i", path, "-map", "0:v", "-f", "null", "-"], ct).ConfigureAwait(false);
        return r.StdErr.Split('\n').Any(l => TileDecoders.Any(d => l.StartsWith(d, StringComparison.Ordinal)))
            ? HealthReport.Broken("corrupt image data (decoder errors)")
            : HealthReport.Ok;
    }

    public async Task<GrayImage?> DecodeDamagedAsync(string path, string format, string pngPath, CancellationToken ct)
    {
        foreach (var input in ImageInputs(path, format, "showinfo"))
        {
            var decoded = await DecodeFrameAsync(["-v", "info", "-y", "-err_detect", "ignore_err", "-flags", "+output_corrupt", .. input, "-frames:v", "1", "-update", "1", pngPath], ct).ConfigureAwait(false);
            var size = ShowInfoSizePattern().Match(decoded.StdErr);
            if (!size.Success || !File.Exists(pngPath))
                continue;
            var gray = await RunFfmpegAsync(["-v", "error", "-f", "image2", "-pattern_type", "none", "-i", pngPath, "-f", "rawvideo", "-pix_fmt", "gray", "-"], ct, binaryStdout: true).ConfigureAwait(false);
            int width = int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), height = int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
            if (gray.StdOutBytes is { } pixels && pixels.Length == width * height)
                return new GrayImage(pixels, width, height, HasErrors: true);
        }
        return null;
    }

    public async Task<bool> CropToPngAsync(string source, int rows, string output, CancellationToken ct)
    {
        await RunFfmpegAsync(["-v", "error", "-y", "-f", "image2", "-pattern_type", "none", "-i", source, "-vf", $"crop=iw:{rows}:0:0", "-frames:v", "1", "-update", "1", output], ct).ConfigureAwait(false);
        return File.Exists(output) && new FileInfo(output).Length > 0;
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
