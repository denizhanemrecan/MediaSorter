using System.Buffers.Binary;
using MediaSorter.Core.Recovery;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Analysis;

public enum HealthStatus
{
    Ok,
    Broken
}

public sealed record HealthReport(HealthStatus Status, string Reason, Defect Defect = Defect.None, long? MediaEnd = null)
{
    public static readonly HealthReport Ok = new(HealthStatus.Ok, string.Empty);
    public static HealthReport Broken(string reason, Defect defect = Defect.Corrupt) => new(HealthStatus.Broken, reason, defect);
    public static HealthReport Concatenated(string reason, long mediaEnd) => new(HealthStatus.Broken, reason, Defect.Concatenated, mediaEnd);
    public bool IsBroken => Status == HealthStatus.Broken;
}

public sealed record VerifyOptions(FfmpegTools? Ffmpeg, bool DecodePhotos, bool ProbeVideos)
{
    public static readonly VerifyOptions StructureOnly = new(null, false, false);
}

public static class HealthChecker
{
    private const long MaxHarmlessTrailingBytes = 64 * 1024;
    private const int BlankedRunBytes = 4096;
    private const int TrailingSampleBytes = 1024 * 1024;
    private static readonly string[] DecodableStills = ["JPEG", "PNG", "GIF", "WEBP", "BMP", "TIFF", "HEIC", "AVIF"];

    public static async Task<HealthReport> CheckAsync(string path, FileType type, VerifyOptions verify, CancellationToken ct)
    {
        try
        {
            var report = type.Format switch
            {
                "JPEG" => CheckJpeg(path),
                "PNG" => CheckPng(path),
                _ when type.IsIsoBmff => CheckIsoBmff(path, type),
                _ => FileCompleteness.Check(path, type)
            };
            if (!report.IsBroken && type.Format is ("HEIC" or "AVIF" or "WEBP" or "JXL"))
                report = CheckForBlankedData(path);
            if (report.IsBroken || verify.Ffmpeg is null)
                return report;

            if (verify.DecodePhotos && type.Kind == MediaKind.Photo && DecodableStills.Contains(type.Format))
                return await verify.Ffmpeg.VerifyImageAsync(path, type.Format, ct).ConfigureAwait(false);
            if (verify.ProbeVideos && type.Kind == MediaKind.Video)
                return await verify.Ffmpeg.ProbeAsync(path, ct).ConfigureAwait(false);
            return report;
        }
        catch (EndOfStreamException)
        {
            return HealthReport.Broken("the file ends too early");
        }
    }

    private static HealthReport CheckForBlankedData(string path) =>
        File.ReadAllBytes(path).AsSpan().IndexOf(new byte[BlankedRunBytes]) >= 0
            ? HealthReport.Broken("part of the picture data is blank")
            : HealthReport.Ok;

    private static HealthReport CheckJpeg(string path)
    {
        var data = File.ReadAllBytes(path);
        int p = 2;
        while (p + 4 <= data.Length)
        {
            if (data[p] != 0xFF)
                return HealthReport.Broken($"corrupt JPEG marker at 0x{p:X}");
            byte marker = data[p + 1];
            if (marker == 0xFF) { p++; continue; }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { p += 2; continue; }
            int len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p + 2));
            if (p + 2 + len > data.Length)
                return HealthReport.Broken("truncated JPEG header");
            if (marker == 0xDA)
            {
                return data.AsSpan(p + 2 + len).IndexOf([(byte)0xFF, (byte)0xD9]) >= 0
                    ? HealthReport.Ok
                    : HealthReport.Broken("truncated JPEG (no end-of-image marker)");
            }
            p += 2 + len;
        }
        return HealthReport.Broken("JPEG has no image data");
    }

    private static HealthReport CheckPng(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> hdr = stackalloc byte[8];
        long p = 8;
        while (p + 12 <= fs.Length)
        {
            fs.Position = p;
            fs.ReadExactly(hdr);
            long len = BinaryPrimitives.ReadUInt32BigEndian(hdr);
            if (hdr[4..8].SequenceEqual("IEND"u8))
                return HealthReport.Ok;
            p += 12 + len;
        }
        return HealthReport.Broken("truncated PNG (no IEND chunk)");
    }

    private static HealthReport CheckIsoBmff(string path, FileType type)
    {
        using var fs = File.OpenRead(path);
        var boxes = IsoBmff.ReadTopLevel(fs);
        var truncated = boxes.FirstOrDefault(b => b.IsTruncated);
        if (truncated is not null)
            return HealthReport.Broken($"truncated: '{truncated.Type}' declares {truncated.DeclaredSize:N0} bytes, file ends {truncated.DeclaredSize - truncated.Size:N0} bytes short");
        string required = type.Kind == MediaKind.Video || type.Format == "CR3" ? "moov" : "meta";
        if (boxes.All(b => b.Type != required))
            return HealthReport.Broken($"missing '{required}' atom");
        return CheckTrailingData(fs, boxes[^1].End);
    }

    private static HealthReport CheckTrailingData(FileStream fs, long contentEnd)
    {
        long trailing = fs.Length - contentEnd;
        if (trailing < MaxHarmlessTrailingBytes)
            return HealthReport.Ok;
        var sample = new byte[(int)Math.Min(trailing, TrailingSampleBytes)];
        fs.Position = contentEnd;
        fs.ReadExactly(sample);
        if (!sample.AsSpan().ContainsAnyExcept((byte)0))
            return HealthReport.Ok;
        if (contentEnd < MaxHarmlessTrailingBytes)
            return HealthReport.Broken($"only {contentEnd:N0} bytes of media structure, the rest is unrelated data");
        return HealthReport.Concatenated($"only the first {contentEnd:N0} bytes are media; {trailing:N0} bytes of unrelated data follow", contentEnd);
    }
}
