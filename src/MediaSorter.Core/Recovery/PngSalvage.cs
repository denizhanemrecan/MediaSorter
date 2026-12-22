using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MediaSorter.Core.Recovery;

internal static class PngSalvage
{
    private const int SignatureBytes = 8, HeaderBytes = 13, ChunkOverhead = 12;
    private const long MaxPixelBytes = 1L << 30;

    public static byte[]? Rebuild(ReadOnlySpan<byte> png)
    {
        byte[]? header = null;
        var kept = new List<(string Type, byte[] Body)>();
        using var compressed = new MemoryStream();
        for (int p = SignatureBytes; p + 8 <= png.Length;)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(png[p..]);
            var type = Encoding.ASCII.GetString(png.Slice(p + 4, 4));
            var body = png.Slice(p + 8, (int)Math.Min(length, png.Length - p - 8));
            if (type == "IHDR" && body.Length == HeaderBytes)
                header = body.ToArray();
            else if (type is "PLTE" or "tRNS" && body.Length == length)
                kept.Add((type, body.ToArray()));
            else if (type == "IDAT")
                compressed.Write(body);
            else if (!type.All(char.IsAsciiLetter))
                break;
            if (length > png.Length)
                break;
            p += (int)length + ChunkOverhead;
        }
        if (header is null || PixelBytes(header) is not { } size)
            return null;

        var pixels = new byte[size];
        compressed.Position = 0;
        if (Inflate(compressed, pixels) == 0)
            return null;

        using var output = new MemoryStream();
        output.Write(png[..SignatureBytes]);
        WriteChunk(output, "IHDR", header);
        foreach (var (type, body) in kept)
            WriteChunk(output, type, body);
        WriteChunk(output, "IDAT", Deflate(pixels));
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static int? PixelBytes(ReadOnlySpan<byte> header)
    {
        const byte interlaced = 1;
        long width = BinaryPrimitives.ReadUInt32BigEndian(header), height = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int channels = header[9] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        long total = (1 + (width * channels * header[8] + 7) / 8) * height;
        return channels == 0 || header[12] == interlaced || total is <= 0 or > MaxPixelBytes ? null : (int)total;
    }

    private static int Inflate(Stream compressed, byte[] pixels)
    {
        const int step = 4096;
        int read = 0;
        try
        {
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            while (read < pixels.Length && zlib.Read(pixels, read, Math.Min(step, pixels.Length - read)) is > 0 and var n)
                read += n;
        }
        catch (InvalidDataException)
        {
        }
        return read;
    }

    private static byte[] Deflate(byte[] pixels)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(pixels);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] body)
    {
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. body];
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
        output.Write(number);
        output.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
        output.Write(number);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (var b in data)
            crc = crc >> 8 ^ CrcTable[(byte)(crc ^ b)];
        return ~crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int bit = 0; bit < 8; bit++)
            c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
        return c;
    }).ToArray();
}
