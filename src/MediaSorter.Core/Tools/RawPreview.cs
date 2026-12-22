using MediaSorter.Core.Analysis;
using MediaSorter.Core.Recovery;

namespace MediaSorter.Core.Tools;

public sealed record RawPreview(byte[] Jpeg, int Orientation)
{
    private const long MaxBytes = 256L * 1024 * 1024;

    public static async Task<RawPreview?> ReadAsync(string path, CancellationToken ct)
    {
        if (new FileInfo(path).Length > MaxBytes)
            return null;
        var data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        var largest = EmbeddedJpeg.Find(data).OrderByDescending(j => (long)j.Width * j.Height).FirstOrDefault();
        if (largest.Length == 0)
            return null;
        var isTiff = data.AsSpan().StartsWith("II"u8) || data.AsSpan().StartsWith("MM"u8);
        var orientation = isTiff ? TiffStructure.Read(new MemoryStream(data, writable: false))?.Orientation ?? 1 : 1;
        return new RawPreview(data[largest.Offset..(largest.Offset + largest.Length)], orientation);
    }
}
