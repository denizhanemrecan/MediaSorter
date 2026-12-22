using System.Buffers.Binary;
using System.Text;

namespace MediaSorter.Core.Analysis;

public enum MediaKind
{
    Unknown,
    Photo,
    Video
}

public sealed record FileType(MediaKind Kind, string Format, string Extension)
{
    public static readonly FileType Unknown = new(MediaKind.Unknown, "Unknown", string.Empty);

    public bool IsIsoBmff => Format is "MP4" or "MOV" or "3GP" or "M4V" or "HEIC" or "AVIF" or "CR3";
    public bool IsRaw => Format is "RAW" or "CR3";
}

public static class FileTypeDetector
{
    private const int ProbeSize = 600;

    public static readonly IReadOnlyDictionary<string, MediaKind> KnownFormats = new Dictionary<string, MediaKind>
    {
        ["JPEG"] = MediaKind.Photo, ["PNG"] = MediaKind.Photo, ["GIF"] = MediaKind.Photo, ["WEBP"] = MediaKind.Photo, ["BMP"] = MediaKind.Photo, ["TIFF"] = MediaKind.Photo,
        ["HEIC"] = MediaKind.Photo, ["AVIF"] = MediaKind.Photo, ["JXL"] = MediaKind.Photo, ["RAW"] = MediaKind.Photo, ["CR3"] = MediaKind.Photo,
        ["MP4"] = MediaKind.Video, ["MOV"] = MediaKind.Video, ["M4V"] = MediaKind.Video, ["3GP"] = MediaKind.Video, ["MKV"] = MediaKind.Video, ["WEBM"] = MediaKind.Video,
        ["AVI"] = MediaKind.Video, ["ASF"] = MediaKind.Video, ["FLV"] = MediaKind.Video, ["MPEG-PS"] = MediaKind.Video, ["MPEG-TS"] = MediaKind.Video, ["M2TS"] = MediaKind.Video
    };

    private static readonly FileType JpegXl = Known("JXL", ".jxl");
    private static ReadOnlySpan<byte> BareJpegXl => [0xFF, 0x0A];

    private static readonly string[] RawTiffExtensions = [".nef", ".nrw", ".arw", ".srf", ".sr2", ".dng", ".orf", ".rw2", ".pef", ".srw", ".erf", ".kdc", ".3fr", ".dcr", ".mef", ".mos", ".iiq", ".raw", ".rwl"];

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jxl", ".gif", ".webp", ".bmp", ".avif", ".cr2", ".cr3", ".raf", ".avi", ".mkv", ".webm", ".flv"
    };

    private static readonly (string Make, string Extension)[] RawMakers =
        [("NIKON", ".nef"), ("SONY", ".arw"), ("PENTAX", ".pef"), ("RICOH", ".pef"), ("SAMSUNG", ".srw"), ("EPSON", ".erf"), ("Hasselblad", ".3fr")];

    private static readonly Dictionary<string, string[]> EquivalentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = [".jpg", ".jpeg", ".jpe", ".jfif"],
        [".tif"] = [".tif", ".tiff"],
        [".mpg"] = [".mpg", ".mpeg", ".mpe", ".vob", ".mod"],
        [".mp4"] = [".mp4", ".m4v"],
        [".mov"] = [".mov", ".qt"],
        [".3gp"] = [".3gp", ".3g2", ".3gpp"],
        [".heic"] = [".heic", ".heif", ".hif"],
        [".m2ts"] = [".m2ts", ".mts"],
        [".ts"] = [".ts", ".m2t", ".mts", ".m2ts", ".tod"],
        [".avi"] = [".avi", ".divx"],
        [".rw2"] = [".rw2", ".raw", ".rwl"],
        [".wmv"] = [".wmv", ".asf"]
    };

    public static FileType Detect(string path)
    {
        Span<byte> buffer = stackalloc byte[ProbeSize];
        int read;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None))
            read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);

        var type = Detect(buffer[..read]);
        if (type == FileType.Unknown && buffer[..read].StartsWith(BareJpegXl) && Path.GetExtension(path).Equals(".jxl", StringComparison.OrdinalIgnoreCase))
            return JpegXl;
        if (type.Format == "TIFF")
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (RawTiffExtensions.Contains(ext))
                return type with { Format = "RAW", Extension = ext };
            if (RawExtensionFor(path, isNamedTiff: EquivalentExtensions[".tif"].Contains(ext)) is { } raw)
                return type with { Format = "RAW", Extension = raw };
        }
        return type;
    }

    private static string? RawExtensionFor(string path, bool isNamedTiff)
    {
        if (TiffStructure.Read(path) is not { } tiff)
            return null;
        if (tiff.IsDng)
            return ".dng";
        return isNamedTiff || !tiff.HasSensorData ? null : RawMakers.FirstOrDefault(m => tiff.Make.StartsWith(m.Make, StringComparison.OrdinalIgnoreCase)).Extension;
    }

    public static FileType Detect(ReadOnlySpan<byte> h)
    {
        if (h.Length < 4)
            return FileType.Unknown;

        if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF)
            return Known("JPEG", ".jpg");
        if (h.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return Known("PNG", ".png");
        if (h.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A]))
            return JpegXl;
        if (h.StartsWith("GIF87a"u8) || h.StartsWith("GIF89a"u8))
            return Known("GIF", ".gif");
        if (h.Length >= 12 && h.StartsWith("RIFF"u8))
        {
            if (h[8..12].SequenceEqual("WEBP"u8)) return Known("WEBP", ".webp");
            if (h[8..12].SequenceEqual("AVI "u8)) return Known("AVI", ".avi");
            return FileType.Unknown;
        }
        if (h.StartsWith("II*\0"u8) || h.StartsWith("MM\0*"u8))
        {
            if (h.Length >= 10 && h[8] == (byte)'C' && h[9] == (byte)'R')
                return Known("RAW", ".cr2");
            return Known("TIFF", ".tif");
        }
        if (h.StartsWith("IIU\0"u8))
            return Known("RAW", ".rw2");
        if (h.StartsWith("IIRO"u8) || h.StartsWith("IIRS"u8) || h.StartsWith("MMOR"u8))
            return Known("RAW", ".orf");
        if (h.StartsWith("FUJIFILMCCD-RAW"u8))
            return Known("RAW", ".raf");
        if (h.Length >= 26 && h[0] == (byte)'B' && h[1] == (byte)'M' && BinaryPrimitives.ReadUInt32LittleEndian(h[14..]) is 12 or 40 or 52 or 56 or 108 or 124)
            return Known("BMP", ".bmp");

        if (h.Length >= 12 && h[4..8].SequenceEqual("ftyp"u8))
            return DetectFtyp(h);
        if (h.Length >= 8 && IsClassicQuickTimeAtom(h[4..8]))
            return Known("MOV", ".mov");

        if (h.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
        {
            bool webm = h.IndexOf("webm"u8) >= 0;
            return Known(webm ? "WEBM" : "MKV", webm ? ".webm" : ".mkv");
        }
        if (h.StartsWith((ReadOnlySpan<byte>)[0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11]))
            return Known("ASF", ".wmv");
        if (h.StartsWith("FLV"u8))
            return Known("FLV", ".flv");
        if (h.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xBA]) || h.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xB3]))
            return Known("MPEG-PS", ".mpg");
        if (h.Length >= 3 * 188 && h[0] == 0x47 && h[188] == 0x47 && h[376] == 0x47)
            return Known("MPEG-TS", ".ts");
        if (h.Length >= 3 * 192 && h[4] == 0x47 && h[196] == 0x47 && h[388] == 0x47)
            return Known("M2TS", ".m2ts");

        return FileType.Unknown;
    }

    public static IReadOnlyCollection<string> KnownExtensions { get; } =
        EquivalentExtensions.Values.SelectMany(group => group).Concat(MediaExtensions).Concat(RawTiffExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool HasMediaExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return EquivalentExtensions.Values.Any(group => group.Contains(ext, StringComparer.OrdinalIgnoreCase))
               || MediaExtensions.Contains(ext)
               || RawTiffExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    public static bool ExtensionMatches(string path, FileType type)
    {
        if (type.Kind == MediaKind.Unknown || string.IsNullOrEmpty(type.Extension))
            return true;
        var ext = Path.GetExtension(path);
        if (ext.Equals(type.Extension, StringComparison.OrdinalIgnoreCase))
            return true;
        return EquivalentExtensions.TryGetValue(type.Extension, out var group)
               && group.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    private static FileType DetectFtyp(ReadOnlySpan<byte> h)
    {
        var major = Encoding.ASCII.GetString(h[8..12]);
        int boxSize = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(h), (uint)h.Length);
        var brands = new List<string> { major };
        for (int i = 16; i + 4 <= boxSize; i += 4)
            brands.Add(Encoding.ASCII.GetString(h[i..(i + 4)]));

        if (brands.Any(b => b is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis"))
            return Known("HEIC", ".heic");
        if (brands.Any(b => b is "avif" or "avis"))
            return Known("AVIF", ".avif");
        if (major is "mif1" or "msf1")
            return Known("HEIC", ".heic");
        if (major == "crx ")
            return Known("CR3", ".cr3");
        if (major == "qt  ")
            return Known("MOV", ".mov");
        if (major.StartsWith("3g", StringComparison.Ordinal))
            return Known("3GP", ".3gp");
        if (major is "M4A " or "M4B " or "M4P " or "F4A ")
            return new(MediaKind.Unknown, "M4A", ".m4a");
        if (major == "M4V ")
            return Known("M4V", ".m4v");
        return Known("MP4", ".mp4");
    }

    private static FileType Known(string format, string extension) => new(KnownFormats[format], format, extension);

    private static bool IsClassicQuickTimeAtom(ReadOnlySpan<byte> type) =>
        type.SequenceEqual("moov"u8) || type.SequenceEqual("mdat"u8) || type.SequenceEqual("wide"u8) ||
        type.SequenceEqual("free"u8) || type.SequenceEqual("skip"u8) || type.SequenceEqual("pnot"u8);
}
