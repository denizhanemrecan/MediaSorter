using System.Buffers.Binary;
using System.Globalization;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Tools;
using MetadataExtractor;
using Directory = System.IO.Directory;

namespace MediaSorter.Core.Recovery;

public sealed record PhotoRecoveryResult(bool Success, string Message, IReadOnlyList<string> Outputs);

public sealed class PhotoRecovery(FfmpegTools ffmpeg)
{
    private const int MinUsefulRows = 64;
    private const int RowBand = 8;
    private const long MaxPaddedBytes = 512L * 1024 * 1024;
    private const ushort OrientationTag = 0x0112;

    public async Task<PhotoRecoveryResult> RecoverAsync(string input, string outputDirectory, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(input, ct).ConfigureAwait(false);
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            return await RecoverOtherAsync(input, FileTypeDetector.Detect(input), data, outputDirectory, ct).ConfigureAwait(false);

        Directory.CreateDirectory(outputDirectory);
        var stem = Path.GetFileNameWithoutExtension(input).Trim();
        var transform = ImageOrientation.Filter(ReadOrientation(input));
        var outputs = new List<string>();
        var notes = new List<string>();
        var tempDir = Path.Combine(Path.GetTempPath(), "mediasorter-photo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var preview = await ExtractPreviewAsync(data, tempDir, ct).ConfigureAwait(false);
            if (preview is { } p)
            {
                var path = UniquePath(outputDirectory, $"{stem}_preview.jpg");
                if (await EncodeAsync(p.Path, transform, null, path, ct).ConfigureAwait(false))
                {
                    outputs.Add(path);
                    notes.Add($"preview {p.Width}x{p.Height}");
                }
            }

            var header = JpegHeader.Parse(data);
            if (header is { } h)
            {
                int intactRows = await FindIntactRowsAsync(input, h, ct).ConfigureAwait(false);
                if (intactRows >= h.Height - h.McuHeight)
                {
                    var path = UniquePath(outputDirectory, $"{stem}_decoded.jpg");
                    if (await EncodeAsync(input, transform, null, path, ct).ConfigureAwait(false))
                    {
                        outputs.Add(path);
                        notes.Add("full image (minor decode errors)");
                    }
                }
                else if (intactRows >= MinUsefulRows)
                {
                    var path = UniquePath(outputDirectory, $"{stem}_partial.jpg");
                    if (await EncodeAsync(input, transform, $"crop=iw:{intactRows}:0:0", path, ct).ConfigureAwait(false))
                    {
                        outputs.Add(path);
                        notes.Add($"top {intactRows}/{h.Height} px ({100.0 * intactRows / h.Height:F0}%)");
                    }
                }
                else
                {
                    notes.Add("no intact rows in main image");
                }
            }

            var timestamp = File.GetLastWriteTime(input);
            foreach (var output in outputs)
                File.SetLastWriteTime(output, timestamp);

            return outputs.Count > 0
                ? new PhotoRecoveryResult(true, string.Join(", ", notes), outputs)
                : new PhotoRecoveryResult(false, notes.Count > 0 ? string.Join(", ", notes) : "nothing salvageable", outputs);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
        }
    }

    private async Task<PhotoRecoveryResult> RecoverOtherAsync(string input, FileType type, byte[] data, string outputDirectory, CancellationToken ct)
    {
        if (type.Kind != MediaKind.Photo)
            return new PhotoRecoveryResult(false, "not a photo", []);

        Directory.CreateDirectory(outputDirectory);
        var stem = Path.GetFileNameWithoutExtension(input).Trim();
        var outputs = new List<string>();
        var notes = new List<string>();
        var tempDir = Directory.CreateTempSubdirectory("mediasorter-photo-").FullName;
        try
        {
            if (await RawPreview.ReadAsync(input, ct).ConfigureAwait(false) is { } preview)
            {
                var source = Path.Combine(tempDir, "preview.jpg");
                await File.WriteAllBytesAsync(source, preview.Jpeg, ct).ConfigureAwait(false);
                var path = UniquePath(outputDirectory, $"{stem}_preview.jpg");
                if (await EncodeAsync(source, ImageOrientation.Filter(preview.Orientation), null, path, ct).ConfigureAwait(false))
                {
                    outputs.Add(path);
                    notes.Add("built-in preview");
                }
            }

            if (type.IsRaw)
                notes.Add("RAW picture data can't be rebuilt");
            else
                await SalvagePictureAsync(input, type, data, tempDir, Path.Combine(outputDirectory, stem), outputs, notes, ct).ConfigureAwait(false);

            var timestamp = File.GetLastWriteTime(input);
            foreach (var output in outputs)
                File.SetLastWriteTime(output, timestamp);
            return new PhotoRecoveryResult(outputs.Count > 0, string.Join(", ", notes), outputs);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
        }
    }

    private async Task SalvagePictureAsync(string input, FileType type, byte[] data, string tempDir, string outputStem, List<string> outputs, List<string> notes, CancellationToken ct)
    {
        var whole = Path.Combine(tempDir, "whole" + type.Extension);
        long expected = FileCompleteness.ExpectedLength(input, type);
        await File.WriteAllBytesAsync(whole, type.Format == "PNG" ? PngSalvage.Rebuild(data) ?? data : Padded(data, expected), ct).ConfigureAwait(false);

        var picture = Path.Combine(tempDir, "picture.png");
        if (await ffmpeg.DecodeDamagedAsync(whole, type.Format, picture, ct).ConfigureAwait(false) is not { } decoded)
        {
            notes.Add($"no readable picture left in this {type.Format}, or this FFmpeg build can't read it");
            return;
        }

        int rows = IntactRowAnalyzer.RowsBeforeFlatEnd(decoded.Pixels, decoded.Width, decoded.Height, RowBand);
        if (rows < Math.Min(MinUsefulRows, decoded.Height))
        {
            notes.Add("no intact rows in the picture");
            return;
        }
        bool isWhole = rows >= decoded.Height - RowBand;
        var path = UniquePath(Path.GetDirectoryName(outputStem)!, Path.GetFileName(outputStem) + (isWhole ? "_decoded.png" : "_partial.png"));
        if (!await ffmpeg.CropToPngAsync(picture, isWhole ? decoded.Height : rows, path, ct).ConfigureAwait(false))
            return;
        outputs.Add(path);
        notes.Add(isWhole ? WholePictureNote(data.Length, expected) : $"top {rows}/{decoded.Height} px ({100.0 * rows / decoded.Height:F0}%)");
    }

    private static string WholePictureNote(long actual, long expected) => expected > actual
        ? $"picture saved, but {100.0 * (expected - actual) / expected:F0}% of its data was missing"
        : "full image (some parts may be damaged)";

    private static byte[] Padded(byte[] data, long expected)
    {
        if (expected <= data.Length || expected > MaxPaddedBytes)
            return data;
        Array.Resize(ref data, (int)expected);
        return data;
    }

    private async Task<(string Path, int Width, int Height)?> ExtractPreviewAsync(byte[] data, string tempDir, CancellationToken ct)
    {
        (string Path, int Width, int Height)? best = null;
        int index = 0;
        foreach (var (start, length) in EmbeddedJpegs(data))
        {
            if (JpegHeader.Parse(data.AsSpan(start, length)) is not { } h || h.Width < 32 || h.Height < 32)
                continue;
            if (best is { } b && h.Width * h.Height <= b.Width * b.Height)
                continue;
            var path = Path.Combine(tempDir, $"preview{index++}.jpg");
            await File.WriteAllBytesAsync(path, data[start..(start + length)], ct).ConfigureAwait(false);
            if ((await ffmpeg.DecodeImageErrorsAsync(path, ct).ConfigureAwait(false)).Count == 0)
                best = (path, h.Width, h.Height);
        }
        return best;
    }

    private static IEnumerable<(int Start, int Length)> EmbeddedJpegs(byte[] d)
    {
        int p = 2;
        while (p + 4 <= d.Length && d[p] == 0xFF)
        {
            byte marker = d[p + 1];
            if (marker == 0xFF) { p++; continue; }
            if (marker is 0xDA or 0xD9) yield break;
            int len = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p + 2));
            int segEnd = Math.Min(d.Length, p + 2 + len);
            if (marker is >= 0xE0 and <= 0xEF)
            {
                int s = p + 4;
                while ((s = IndexOf(d, s, segEnd, [0xFF, 0xD8, 0xFF])) >= 0)
                {
                    int e = IndexOf(d, s + 3, segEnd, [0xFF, 0xD9]);
                    if (e < 0)
                        break;
                    yield return (s, e + 2 - s);
                    s = e + 2;
                }
            }
            p = segEnd;
        }
    }

    private async Task<int> FindIntactRowsAsync(string input, JpegHeader h, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(ffmpeg.Ffmpeg,
            ["-hide_banner", "-nostdin", "-v", "quiet", "-noautorotate", "-f", "image2", "-i", input,
             "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "gray", "-"], null, ct, binaryStdout: true).ConfigureAwait(false);
        var luma = r.StdOutBytes;
        if (luma is null || luma.Length != h.Width * h.Height)
            return 0;
        return IntactRowAnalyzer.IntactRows(luma, h.Width, h.Height, h.McuHeight);
    }

    private async Task<bool> EncodeAsync(string input, string? orientation, string? crop, string output, CancellationToken ct)
    {
        var filters = string.Join(",", new[] { crop, orientation }.Where(f => !string.IsNullOrEmpty(f)));
        var args = new List<string> { "-v", "error", "-y", "-noautorotate", "-f", "image2", "-i", input, "-frames:v", "1" };
        if (filters.Length > 0)
            args.AddRange(["-vf", filters]);
        args.AddRange(["-q:v", "2", "-update", "1", output]);
        await ffmpeg.RunFfmpegAsync(args, ct).ConfigureAwait(false);
        return File.Exists(output) && new FileInfo(output).Length > 0;
    }

    private static int ReadOrientation(string path)
    {
        try
        {
            foreach (var dir in ImageMetadataReader.ReadMetadata(path))
                if (dir.Name == "Exif IFD0" && dir.TryGetInt32(OrientationTag, out int o))
                    return o;
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException)
        {
        }
        return 1;
    }

    private static string UniquePath(string dir, string fileName)
    {
        var path = Path.Combine(dir, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int n = 1; File.Exists(path); n++)
            path = Path.Combine(dir, $"{stem} ({n}){ext}");
        return path;
    }

    private static int IndexOf(byte[] d, int from, int end, ReadOnlySpan<byte> pattern)
    {
        if (from >= end)
            return -1;
        int i = d.AsSpan(from, end - from).IndexOf(pattern);
        return i < 0 ? -1 : from + i;
    }
}

internal readonly record struct JpegHeader(int Width, int Height, int McuHeight)
{
    public static JpegHeader? Parse(ReadOnlySpan<byte> d)
    {
        int p = 2;
        while (p + 4 <= d.Length)
        {
            if (d[p] != 0xFF)
                return null;
            byte m = d[p + 1];
            if (m == 0xFF) { p++; continue; }
            if (m is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { p += 2; continue; }
            int len = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 2)..]);
            bool isSof = m is >= 0xC0 and <= 0xCF && m is not (0xC4 or 0xC8 or 0xCC);
            if (isSof && p + 10 <= d.Length)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 5)..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 7)..]);
                int components = d[p + 9];
                int maxV = 1;
                for (int c = 0; c < components && p + 12 + c * 3 < d.Length; c++)
                    maxV = Math.Max(maxV, d[p + 11 + c * 3] & 0x0F);
                return width > 0 && height > 0 ? new JpegHeader(width, height, 8 * maxV) : null;
            }
            if (m == 0xDA)
                return null;
            p += 2 + len;
        }
        return null;
    }
}

public static class IntactRowAnalyzer
{
    private const double FlatBandStdDev = 1.5;
    private const double MinCrossJump = 12;

    public static int RowsBeforeFlatEnd(byte[] luma, int width, int height, int band)
    {
        int bands = height / band;
        if (bands == 0 || BandStdDev(luma, width, (bands - 1) * band, band) >= FlatBandStdDev)
            return height;
        while (bands > 0 && BandStdDev(luma, width, (bands - 1) * band, band) < FlatBandStdDev)
            bands--;
        return bands * band;
    }

    public static int IntactRows(byte[] luma, int width, int height, int mcu)
    {
        int bands = height / mcu;
        int end = bands;
        while (end > 0 && BandStdDev(luma, width, (end - 1) * mcu, mcu) < FlatBandStdDev)
            end--;
        if (end <= 1)
            return end * mcu;

        var cross = new double[end];
        var intra = new double[end];
        for (int b = 1; b < end; b++)
        {
            int y = b * mcu;
            cross[b] = RowDiff(luma, width, y, y - 1);
            var samples = new List<double>();
            for (int k = 2; k < mcu - 1; k += 3)
            {
                if (y + k < height) samples.Add(RowDiff(luma, width, y + k, y + k - 1));
                samples.Add(RowDiff(luma, width, y - k, y - k - 1));
            }
            intra[b] = Median(samples);
        }

        int head = Math.Max(3, (end - 1) / 10);
        double baseline = Median(intra.Skip(1).Take(head).ToList());
        for (int b = 1; b < end; b++)
        {
            if (cross[b] > Math.Max(Math.Max(6 * intra[b], 3 * baseline), MinCrossJump))
                return b * mcu;
        }
        return end * mcu;
    }

    private static double RowDiff(byte[] g, int width, int y0, int y1)
    {
        long sum = 0;
        int a = y0 * width, b = y1 * width;
        for (int x = 0; x < width; x++)
            sum += Math.Abs(g[a + x] - g[b + x]);
        return (double)sum / width;
    }

    private static double BandStdDev(byte[] g, int width, int y, int rows)
    {
        double sum = 0, sumSq = 0;
        long n = 0;
        for (int r = y; r < y + rows; r += 2)
        for (int x = 0; x < width; x += 4)
        {
            double v = g[r * width + x];
            sum += v;
            sumSq += v * v;
            n++;
        }
        double mean = sum / n;
        return Math.Sqrt(Math.Max(0, sumSq / n - mean * mean));
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
            return 0;
        values.Sort();
        return values[values.Count / 2];
    }
}
