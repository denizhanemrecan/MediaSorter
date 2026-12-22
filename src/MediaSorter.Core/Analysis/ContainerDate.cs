using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MediaSorter.Core.Analysis;

internal static class ContainerDate
{
    private const int HeadBytes = 1 << 20;
    private const int AsfCreatedOffset = 48;

    private static readonly byte[] AsfFileProperties = [0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11, 0x8E, 0xE4, 0x00, 0xC0, 0x0C, 0x20, 0x53, 0x65];

    private static readonly string[] CameraFormats =
    [
        "ddd MMM d HH:mm:ss yyyy", "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy:MM:dd HH:mm:ss", "yyyy/MM/dd HH:mm", "yyyy-MM-dd", "yyyy/MM/dd", "yyyy:MM:dd"
    ];

    public static bool TryRead(string path, FileType type, out DateTime value, out string detail)
    {
        value = default;
        detail = $"{type.Format} header";
        if (type.Format is not ("MKV" or "WEBM" or "AVI" or "ASF" or "FLV" or "MPEG-TS" or "M2TS"))
            return false;
        byte[] head;
        try
        {
            head = FileHead.Read(path, HeadBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        var date = type.Format switch
        {
            "MKV" or "WEBM" => Matroska.CreatedUtc(head)?.ToLocalTime(),
            "AVI" => RiffText(head, "IDIT"u8) ?? RiffText(head, "ICRD"u8),
            "ASF" => AsfCreated(head),
            "FLV" => FlvText(head, "creationdate"u8) ?? FlvText(head, "creation_time"u8),
            _ => Avchd.RecordedAt(head, hasTimecodes: type.Format == "M2TS")
        };
        value = date ?? default;
        return date is not null;
    }

    public static DateTime? Parse(string text)
    {
        text = text.Trim('\0', ' ', '\n', '\r', '\t');
        if (DateTime.TryParseExact(text, CameraFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var plain))
            return plain;
        if (text.Length < "yyyy-MM-ddTHH:mm".Length || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var zoned))
            return null;
        return text.EndsWith('Z') ? zoned.LocalDateTime : zoned.DateTime;
    }

    private static DateTime? RiffText(ReadOnlySpan<byte> head, ReadOnlySpan<byte> chunk)
    {
        int at = head.IndexOf(chunk);
        if (at < 0 || at + 8 > head.Length)
            return null;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(head[(at + 4)..]);
        return length <= 64 && at + 8 + length <= head.Length ? Parse(Encoding.ASCII.GetString(head.Slice(at + 8, (int)length))) : null;
    }

    private static DateTime? AsfCreated(ReadOnlySpan<byte> head)
    {
        int at = head.IndexOf(AsfFileProperties);
        if (at < 0 || at + AsfCreatedOffset + 8 > head.Length)
            return null;
        long fileTime = BinaryPrimitives.ReadInt64LittleEndian(head[(at + AsfCreatedOffset)..]);
        return fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime).ToLocalTime() : null;
    }

    private static DateTime? FlvText(ReadOnlySpan<byte> head, ReadOnlySpan<byte> key)
    {
        const byte text = 2;
        int at = head.IndexOf(key);
        if (at < 0 || at + key.Length + 3 > head.Length || head[at + key.Length] != text)
            return null;
        int start = at + key.Length + 3;
        int length = BinaryPrimitives.ReadUInt16BigEndian(head[(start - 2)..]);
        return start + length <= head.Length ? Parse(Encoding.UTF8.GetString(head.Slice(start, length))) : null;
    }
}
