using System.Buffers.Binary;
using MediaSorter.Core.Recovery;

namespace MediaSorter.Core.Analysis;

internal static class FileCompleteness
{
    private const int HeadBytes = 64 * 1024;
    private const long HarmlessShortfall = 4096;
    private const int AsfSizeOffset = 40;

    private static readonly byte[] AsfFileProperties = [0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11, 0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65];

    public static HealthReport Check(string path, FileType type)
    {
        if (type.Format == "GIF")
            return CheckGif(path);
        long expected = ExpectedLength(path, type);
        long missing = expected - new FileInfo(path).Length;
        long allowed = type.Kind == MediaKind.Video ? HarmlessShortfall : 0;
        return missing > allowed
            ? HealthReport.Broken($"truncated {type.Format}: {missing:N0} of {expected:N0} bytes are missing")
            : HealthReport.Ok;
    }

    public static long ExpectedLength(string path, FileType type)
    {
        if (type.IsIsoBmff || type.Format == "JXL" && FileHead.Read(path, 1) is [0])
            return MovieLength(path);
        if (type.Format == "TIFF" || type.Format == "RAW" && type.Extension is not (".raf" or ".rw2"))
            return TiffStructure.Read(path)?.DataEnd ?? 0;
        var head = FileHead.Read(path, HeadBytes);
        return type.Format switch
        {
            "RAW" when type.Extension == ".raf" => RafLength(head),
            "WEBP" or "AVI" => 8L + BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)),
            "BMP" => BmpLength(head),
            "MKV" or "WEBM" => Matroska.DeclaredLength(head) ?? 0,
            "ASF" => AsfLength(head),
            _ => 0
        };
    }

    private static long MovieLength(string path)
    {
        using var file = File.OpenRead(path);
        return IsoBmff.ReadTopLevel(file).Select(b => b.Offset + b.DeclaredSize).DefaultIfEmpty().Max();
    }

    private static long BmpLength(ReadOnlySpan<byte> head)
    {
        const int infoHeader = 40;
        if (head.Length < 34 || BinaryPrimitives.ReadUInt32LittleEndian(head[14..]) < infoHeader || BinaryPrimitives.ReadUInt32LittleEndian(head[30..]) is not (0 or 3))
            return 0;
        long width = BinaryPrimitives.ReadInt32LittleEndian(head[18..]);
        long height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(head[22..]));
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(head[28..]);
        return BinaryPrimitives.ReadUInt32LittleEndian(head[10..]) + (width * bits + 31) / 32 * 4 * height;
    }

    private static long RafLength(ReadOnlySpan<byte> head)
    {
        const int jpeg = 84, pixels = 100;
        if (head.Length < pixels + 8)
            return 0;
        return Math.Max(SpanEnd(head[jpeg..]), SpanEnd(head[pixels..]));
    }

    private static long SpanEnd(ReadOnlySpan<byte> pair) => (long)BinaryPrimitives.ReadUInt32BigEndian(pair) + BinaryPrimitives.ReadUInt32BigEndian(pair[4..]);

    private static long AsfLength(ReadOnlySpan<byte> head)
    {
        int at = head.IndexOf(AsfFileProperties);
        return at < 0 || at + AsfSizeOffset + 8 > head.Length ? 0 : BinaryPrimitives.ReadInt64LittleEndian(head[(at + AsfSizeOffset)..]);
    }

    private static HealthReport CheckGif(string path)
    {
        const int header = 13;
        const byte extension = 0x21, image = 0x2C, trailer = 0x3B;
        var data = File.ReadAllBytes(path);
        if (data.Length < header)
            return HealthReport.Broken("truncated GIF header");
        int p = header + ColorTable(data[10]);
        while (p < data.Length)
        {
            int body;
            switch (data[p])
            {
                case trailer:
                    return HealthReport.Ok;
                case extension:
                    body = p + 2;
                    break;
                case image when p + 10 <= data.Length:
                    body = p + 11 + ColorTable(data[p + 9]);
                    break;
                case image:
                    return Truncated();
                default:
                    return HealthReport.Ok;
            }
            while (body < data.Length && data[body] != 0)
                body += data[body] + 1;
            if (body >= data.Length)
                return Truncated();
            p = body + 1;
        }
        return HealthReport.Ok;

        static HealthReport Truncated() => HealthReport.Broken("truncated GIF (the last frame is cut off)");
        static int ColorTable(byte flags) => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 7) + 1);
    }
}
