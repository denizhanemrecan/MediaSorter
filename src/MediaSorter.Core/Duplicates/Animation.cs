using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Duplicates;

public static class Animation
{
    private const int HeaderBytes = 64;
    private const int WebpAnimationFlag = 2;

    public static bool IsAnimated(string path, FileType type) => type.Format switch
    {
        "GIF" => GifLayout.Read(File.ReadAllBytes(path)) is { Frames: > 1 },
        "PNG" => HasAnimationChunk(File.ReadAllBytes(path)),
        "WEBP" => ReadHeader(path) is var header && header.AsSpan(12).StartsWith("VP8X"u8) && (header[20] & WebpAnimationFlag) != 0,
        "AVIF" => ReadHeader(path).AsSpan().IndexOf("avis"u8) >= 0,
        _ => false
    };

    private static bool HasAnimationChunk(ReadOnlySpan<byte> png)
    {
        int pixels = png.IndexOf("IDAT"u8);
        return (pixels < 0 ? png : png[..pixels]).IndexOf("acTL"u8) >= 0;
    }

    private static byte[] ReadHeader(string path)
    {
        using var stream = File.OpenRead(path);
        var header = new byte[HeaderBytes];
        stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return header;
    }
}
