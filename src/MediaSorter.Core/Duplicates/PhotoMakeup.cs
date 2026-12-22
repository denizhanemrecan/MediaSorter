using System.Buffers.Binary;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Duplicates;

public enum EmbeddedExtra
{
    None,
    Video,
    Picture,
    Padding,
    Unknown
}

public sealed record JpegCompression(int Width, int Height, IReadOnlyList<int> LumaSteps, string ColorDetail)
{
    private static readonly int[] StandardLumaSteps =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40, 26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87, 95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99
    ];

    public double Coarseness { get; } = LumaSteps.Zip(StandardLumaSteps, (step, standard) => 100.0 * step / standard).Average();

    public int Quality => (int)Math.Clamp(Math.Round(Coarseness <= 100 ? 100 - Coarseness / 2 : 5000 / Coarseness), 1, 100);
}

public sealed record PhotoMakeup(long PictureBytes, long InfoBytes, long ExtraBytes, EmbeddedExtra Extra, JpegCompression? Jpeg = null, int Pages = 1)
{
    private const long LargestFile = 512L << 20;

    private static ReadOnlySpan<byte> JpegStart => [0xFF, 0xD8, 0xFF];

    public static PhotoMakeup? Read(string path, FileType type)
    {
        try
        {
            if (new FileInfo(path).Length > LargestFile)
                return null;
            var data = File.ReadAllBytes(path);
            return type.Format switch
            {
                "JPEG" => ReadJpeg(data),
                "PNG" => ReadPng(data),
                "WEBP" => ReadWebp(data),
                "GIF" => GifLayout.Read(data) is { } gif ? new PhotoMakeup(gif.End - gif.InfoBytes, gif.InfoBytes, data.Length - gif.End, Identify(data.AsSpan(gif.End))) : null,
                "BMP" => new PhotoMakeup(data.Length, 0, 0, EmbeddedExtra.None),
                "HEIC" or "AVIF" => ReadHeif(data),
                "JXL" => ReadJpegXl(data),
                "TIFF" => ReadTiff(data),
                "RAW" or "CR3" => RawPhoto.ReadMakeup(data),
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static PhotoMakeup ReadJpegXl(byte[] data)
    {
        long picture = Recovery.IsoBmff.ReadTopLevel(data).Where(b => b.Type is "jxlc" or "jxlp").Sum(b => b.Size);
        return picture == 0
            ? new PhotoMakeup(data.Length, 0, 0, EmbeddedExtra.None)
            : new PhotoMakeup(picture, Math.Max(0, data.Length - picture), 0, EmbeddedExtra.None);
    }

    private static PhotoMakeup? ReadTiff(byte[] data) => TiffLayout.ReadPages(data) is { } tiff
        ? new PhotoMakeup(tiff.PictureBytes, Math.Max(0, data.Length - tiff.PictureBytes - tiff.OtherImageBytes), tiff.OtherImageBytes,
            tiff.OtherImageBytes > 0 ? EmbeddedExtra.Picture : EmbeddedExtra.None, Pages: tiff.Pages.Count)
        : null;

    private static PhotoMakeup? ReadHeif(byte[] data)
    {
        if (HeifLayout.Read(data) is not { } heif)
            return null;
        if (!heif.HasVideo)
            return new PhotoMakeup(heif.PictureBytes, Math.Max(0, data.Length - heif.PictureBytes - heif.ExtraPictureBytes), heif.ExtraPictureBytes, heif.ExtraPictureBytes > 0 ? EmbeddedExtra.Picture : EmbeddedExtra.None);
        long video = Recovery.IsoBmff.ReadTopLevel(data).Where(b => b.Type == "mpvd").Sum(b => b.Size);
        return new PhotoMakeup(heif.PictureBytes + heif.ExtraPictureBytes, Math.Max(0, data.Length - heif.PictureBytes - heif.ExtraPictureBytes - video), video, EmbeddedExtra.Video);
    }

    internal static PhotoMakeup? ReadJpeg(ReadOnlySpan<byte> data)
    {
        var tables = new Dictionary<int, int[]>();
        (int Width, int Height, int LumaTable, string ColorDetail)? frame = null;
        long info = 0;
        int at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
                return null;
            byte marker = data[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            if (marker == 0xD9)
                break;
            if (marker is 0x01 or >= 0xD0 and <= 0xD7)
            {
                at += 2;
                continue;
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2 || at + 2 + length > data.Length)
                return null;
            var body = data.Slice(at + 4, length - 2);
            if (marker is >= 0xE0 and <= 0xEF or 0xFE)
                info += 2 + length;
            else if (marker == 0xDB)
                ReadTables(body, tables);
            else if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && body.Length >= 9)
                frame = ReadFrame(body);
            at += 2 + length;
            if (marker == 0xDA)
                at = SkipScan(data, at);
        }

        int end = at + 1 < data.Length && data[at] == 0xFF && data[at + 1] == 0xD9 ? at + 2 : data.Length;
        var jpeg = frame is { } f && tables.TryGetValue(f.LumaTable, out var steps) ? new JpegCompression(f.Width, f.Height, steps, f.ColorDetail) : null;
        return new PhotoMakeup(end - info, info, data.Length - end, Identify(data[end..]), jpeg);
    }

    private static int SkipScan(ReadOnlySpan<byte> data, int at)
    {
        while (at + 1 < data.Length)
        {
            int next = data[at..].IndexOf((byte)0xFF);
            if (next < 0 || at + next + 1 >= data.Length)
                return data.Length;
            at += next;
            if (data[at + 1] is not (0x00 or >= 0xD0 and <= 0xD7))
                return at;
            at += 2;
        }
        return data.Length;
    }

    private static void ReadTables(ReadOnlySpan<byte> body, Dictionary<int, int[]> tables)
    {
        while (body.Length > 0)
        {
            bool wide = body[0] >> 4 != 0;
            int size = 1 + (wide ? 128 : 64);
            if (body.Length < size)
                return;
            var steps = new int[64];
            for (int i = 0; i < 64; i++)
                steps[i] = wide ? BinaryPrimitives.ReadUInt16BigEndian(body[(1 + 2 * i)..]) : body[1 + i];
            tables[body[0] & 15] = steps;
            body = body[size..];
        }
    }

    private static (int, int, int, string) ReadFrame(ReadOnlySpan<byte> body)
    {
        int height = BinaryPrimitives.ReadUInt16BigEndian(body[1..]);
        int width = BinaryPrimitives.ReadUInt16BigEndian(body[3..]);
        bool hasColor = body[5] >= 3 && body.Length >= 15;
        var color = !hasColor ? "gray" : (body[7], body[10]) switch
        {
            (0x22, 0x11) => "4:2:0",
            (0x21, 0x11) => "4:2:2",
            var (luma, chroma) when luma == chroma => "4:4:4",
            _ => "other"
        };
        return (width, height, body[8], color);
    }

    private static PhotoMakeup? ReadPng(ReadOnlySpan<byte> data)
    {
        long info = 0;
        int at = 8;
        while (at + 12 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            if (length > data.Length - at - 12)
                return null;
            var name = data.Slice(at + 4, 4);
            at += 12 + (int)length;
            if (name.SequenceEqual("IEND"u8))
                break;
            if (!name.SequenceEqual("IDAT"u8) && !name.SequenceEqual("IHDR"u8) && !name.SequenceEqual("PLTE"u8) && !name.SequenceEqual("tRNS"u8))
                info += 12 + length;
        }
        return new PhotoMakeup(at - info, info, data.Length - at, Identify(data[at..]));
    }

    private static PhotoMakeup? ReadWebp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            return null;
        long end = Math.Min(data.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
        long info = 0;
        long at = 12;
        while (at + 8 <= end)
        {
            var name = data.Slice((int)at, 4);
            long size = 8L + BinaryPrimitives.ReadUInt32LittleEndian(data[((int)at + 4)..]);
            size += size & 1;
            if (at + size > end)
                break;
            if (name.SequenceEqual("EXIF"u8) || name.SequenceEqual("XMP "u8) || name.SequenceEqual("ICCP"u8))
                info += size;
            at += size;
        }
        return new PhotoMakeup(end - info, info, data.Length - end, Identify(data[(int)end..]));
    }

    private static EmbeddedExtra Identify(ReadOnlySpan<byte> extra)
    {
        if (extra.IsEmpty)
            return EmbeddedExtra.None;
        if (extra.IndexOfAnyExcept((byte)0) < 0)
            return EmbeddedExtra.Padding;
        int movie = extra.IndexOf("ftyp"u8);
        if (movie >= 4 && BinaryPrimitives.ReadUInt32BigEndian(extra[(movie - 4)..]) is >= 16 and <= 256)
            return EmbeddedExtra.Video;
        return extra.IndexOf(JpegStart) >= 0 ? EmbeddedExtra.Picture : EmbeddedExtra.Unknown;
    }
}
