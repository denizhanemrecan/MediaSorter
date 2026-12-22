using System.Buffers.Binary;
using System.Text;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

internal static class SampleFormats
{
    public static readonly DateTime TakenUtc = new(2019, 7, 5, 10, 20, 30, DateTimeKind.Utc);
    public static DateTime TakenAt => TakenUtc.ToLocalTime();

    private const string Location = "+41.0082+028.9784/";

    public static byte[] Matroska(byte[]? padding = null)
    {
        var date = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(date, (TakenUtc - new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks * 100);
        byte[] info = [0x44, 0x61, 0x88, .. date];
        byte[] tags = [0x12, 0x54, 0xC3, 0x67, .. Sized(Encoding.ASCII.GetBytes("LOCATION\0" + Location))];
        byte[] segment = [0x15, 0x49, 0xA9, 0x66, .. Sized(info), .. tags, 0xEC, .. Sized(padding ?? [])];
        return [0x1A, 0x45, 0xDF, 0xA3, .. Sized("matroska"u8), 0x18, 0x53, 0x80, 0x67, .. Sized(segment)];
    }

    public static byte[] Avi(byte[]? padding = null)
    {
        byte[] text = [.. "FRI JUL  5 13:20:30 2019\n\0"u8];
        byte[] chunk = [.. "IDIT"u8, .. Little(text.Length), .. text];
        return [.. "RIFF"u8, .. Little(4 + chunk.Length + (padding?.Length ?? 0)), .. "AVI "u8, .. chunk, .. padding ?? []];
    }

    public static byte[] Flv()
    {
        byte[] date = [.. "2019-07-05T10:20:30Z"u8];
        return [.. "FLV\x01"u8, .. new byte[20], .. "creationdate"u8, 2, 0, (byte)date.Length, .. date];
    }

    public static byte[] Asf()
    {
        var body = new byte[80];
        byte[] guid = [0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11, 0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65];
        guid.CopyTo(body, 0);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(48), TakenUtc.ToFileTimeUtc());
        return [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C, .. new byte[14], .. body];
    }

    public static byte[] Avchd(bool hasTimecodes)
    {
        byte[] note = [.. "MDPM"u8, 2, 0x18, 0, 0x20, 0x19, 0x07, 0x19, 0x05, 0x13, 0x20, 0x30];
        var stream = new List<byte>();
        for (int packet = 0; packet < 4; packet++)
        {
            var payload = Enumerable.Repeat((byte)0xAA, 184).ToArray();
            if (packet == 1)
                note.AsSpan(0, 10).CopyTo(payload.AsSpan(174));
            if (packet == 2)
                note.AsSpan(10).CopyTo(payload);
            if (hasTimecodes)
                stream.AddRange(new byte[4]);
            stream.AddRange([0x47, 0x10, 0x11, 0x10, .. payload]);
        }
        return [.. stream];
    }

    public static byte[] Tiff(string magic = "II*\0", string make = "", bool isDng = false, bool hasSensorData = false, int pictureBytes = 256)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        byte[] date = [.. "2019:07:05 13:20:30\0"u8];
        int entries = 4 + (isDng ? 1 : 0) + (hasSensorData ? 1 : 0);
        int makeAt = 8 + 2 + entries * 12 + 4;
        int dateAt = makeAt + make.Length + 1;
        int pictureAt = dateAt + date.Length;
        writer.Write(Encoding.ASCII.GetBytes(magic));
        writer.Write(8);
        writer.Write((ushort)entries);
        if (hasSensorData)
            Entry(0x0106, 3, 1, 32803);
        Entry(0x010F, 2, make.Length + 1, makeAt);
        Entry(0x0111, 4, 1, pictureAt);
        Entry(0x0117, 4, 1, pictureBytes);
        Entry(0x0132, 2, date.Length, dateAt);
        if (isDng)
            Entry(0xC612, 1, 4, 0x0401);
        writer.Write(0);
        writer.Write(Encoding.ASCII.GetBytes(make + "\0"));
        writer.Write(date);
        writer.Write(new byte[pictureBytes]);
        return stream.ToArray();

        void Entry(ushort tag, ushort type, int count, int value)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            writer.Write(value);
        }
    }

    public static byte[] Ftyp(string major, params string[] others)
    {
        var brands = Encoding.ASCII.GetBytes(major + "\0\0\0\0" + string.Concat(others));
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, 8 + brands.Length);
        return [.. size, .. "ftyp"u8, .. brands];
    }

    public static byte[] MovieWith(byte[] details)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, 8 + details.Length);
        return [.. Ftyp("mp42", "isom"), .. size, .. "moov"u8, .. details];
    }

    public static byte[] Heic() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.heic"));

    public static byte[] JpegXl() => [0, 0, 0, 12, .. "JXL "u8, 0x0D, 0x0A, 0x87, 0x0A, .. Ftyp("jxl "), .. Box("Exif", [0, 0, 0, 0, .. Tiff()]), .. Box("jxlc", new byte[300])];

    private static byte[] Box(string type, byte[] body) => [.. Big(8 + body.Length), .. Encoding.ASCII.GetBytes(type), .. body];

    private static byte[] Big(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] LocatedMovie() => MovieWith([0, 0, 0, 30, 0xA9, .. "xyz"u8, 0, 18, 0x15, 0xC7, .. Encoding.ASCII.GetBytes(Location)]);

    public static async Task<string> EncodeAsync(TempFolder temp, string fileName, string codec, int seconds = 4, string filter = "null")
    {
        var path = temp.At(fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var result = await FfmpegTools.Locate()!.RunFfmpegAsync(["-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size=640x576:rate=25:duration={seconds}",
            "-vf", filter, "-c:v", codec, "-q:v", "4", "-metadata", "creation_time=2019-07-05T10:20:30Z", "-pix_fmt", "yuv420p", path], CancellationToken.None);
        Assert.True(File.Exists(path), result.StdErr);
        return path;
    }

    private static byte[] Sized(ReadOnlySpan<byte> body)
    {
        var size = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(size, body.Length);
        size[0] = 1;
        return [.. size, .. body];
    }

    private static byte[] Little(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }
}
