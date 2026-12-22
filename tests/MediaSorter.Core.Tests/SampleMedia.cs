using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MediaSorter.Core.Tests;

internal static class SampleMedia
{
    public static byte[] Jpeg(DateTime? takenAt = null, int seed = 1)
    {
        using var stream = new MemoryStream();
        stream.Write([0xFF, 0xD8]);
        if (takenAt is { } date)
            WriteSegment(stream, 0xE1, Exif(date));
        WriteSegment(stream, 0xDA, [1, 1, 0, 0, 63, 0]);
        stream.Write(Enumerable.Range(0, 64).Select(i => (byte)((i * 7 + seed) % 200)).ToArray());
        stream.Write([0xFF, 0xD9]);
        return stream.ToArray();
    }

    public static byte[] CameraJpeg(DateTime takenAt, DateTime? savedAt = null, string software = "16.5.1", bool complete = true) =>
        WithCameraData(Jpeg(), takenAt, savedAt, software, complete);

    public static byte[] WithCameraData(byte[] jpeg, DateTime takenAt, DateTime? savedAt = null, string software = "16.5.1", bool complete = true)
    {
        using var stream = new MemoryStream();
        stream.Write([0xFF, 0xD8]);
        WriteSegment(stream, 0xE1, CameraExif(takenAt, savedAt ?? takenAt, software, complete));
        stream.Write(jpeg.AsSpan(2));
        return stream.ToArray();
    }

    private static byte[] CameraExif(DateTime takenAt, DateTime savedAt, string software, bool complete)
    {
        const int mainStart = 8, mainEntries = 5, entrySize = 12;
        const int shotStart = mainStart + 2 + mainEntries * entrySize + 4;
        int shotEntries = complete ? 2 : 1;
        int thumbnailStart = shotStart + 2 + shotEntries * entrySize + 4;
        int dataStart = thumbnailStart + (complete ? 2 + entrySize + 4 : 0);
        using var directories = new MemoryStream();
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(directories);

        writer.Write("Exif\0\0II*\0"u8);
        writer.Write(mainStart);
        writer.Write((ushort)mainEntries);
        WriteText(0x010F, "Apple");
        WriteText(0x0110, "iPhone 6");
        WriteText(0x0131, software);
        WriteText(0x0132, ExifDate(savedAt));
        WriteEntry(0x8769, 4, 1, shotStart);
        writer.Write(complete ? thumbnailStart : 0);

        writer.Write((ushort)shotEntries);
        WriteText(0x9003, ExifDate(takenAt));
        if (complete)
            WriteData(0x927C, 7, new byte[16]);
        writer.Write(0);

        if (complete)
        {
            writer.Write((ushort)1);
            WriteEntry(0x0103, 3, 1, 6);
            writer.Write(0);
        }
        writer.Write(data.ToArray());
        return directories.ToArray();

        void WriteText(ushort tag, string text) => WriteData(tag, 2, Encoding.ASCII.GetBytes(text + "\0"));

        void WriteData(ushort tag, ushort type, byte[] body)
        {
            byte[] padded = [.. body, .. new byte[Math.Max(0, 5 - body.Length)]];
            WriteEntry(tag, type, padded.Length, dataStart + (int)data.Length);
            data.Write(padded);
        }

        void WriteEntry(ushort tag, ushort type, int count, int value)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            writer.Write(value);
        }
    }

    private static string ExifDate(DateTime date) => date.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public static byte[] Png(int seed = 1, string? comment = null, int width = 160, int height = 120, bool inverted = false, bool changedPixel = false)
    {
        var rows = new byte[height * (1 + width * 3)];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int offset = y * (1 + width * 3) + 1 + x * 3;
                int value = (x * (seed + 1) + y * 2) % 256;
                rows[offset] = (byte)(inverted ? 255 - value : value);
                rows[offset + 1] = rows[offset];
                rows[offset + 2] = (byte)(rows[offset] / 2);
            }

        if (changedPixel)
            rows[^2] ^= 1;

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(rows);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR", header);
        if (comment is not null)
            WriteChunk(png, "tEXt", Encoding.ASCII.GetBytes($"Comment\0{comment}"));
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    public static byte[] Mp4(DateTime createdUtc)
    {
        var movieHeader = new byte[100];
        uint seconds = (uint)(createdUtc - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(4), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(8), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(12), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(16), 1000);
        return [.. Box("ftyp", [.. "isom"u8, 0, 0, 2, 0, .. "isom"u8, .. "mp41"u8]), .. Box("moov", Box("mvhd", movieHeader))];
    }

    private static byte[] Box(string type, byte[] body)
    {
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] Exif(DateTime date)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("Exif\0\0II*\0"u8);
        writer.Write(8);
        WriteDirectory(writer, tag: 0x8769, type: 4, count: 1, value: 26);
        WriteDirectory(writer, tag: 0x9003, type: 2, count: 20, value: 44);
        writer.Write(Encoding.ASCII.GetBytes(date.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "\0"));
        return stream.ToArray();
    }

    private static void WriteDirectory(BinaryWriter writer, ushort tag, ushort type, int count, int value)
    {
        writer.Write((ushort)1);
        writer.Write(tag);
        writer.Write(type);
        writer.Write(count);
        writer.Write(value);
        writer.Write(0);
    }

    private static void WriteSegment(Stream stream, byte marker, byte[] body)
    {
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(body.Length + 2));
        stream.Write([0xFF, marker]);
        stream.Write(length);
        stream.Write(body);
    }

    private static void WriteChunk(Stream stream, string type, byte[] body)
    {
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. body];
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
        stream.Write(number);
        stream.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
        stream.Write(number);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
