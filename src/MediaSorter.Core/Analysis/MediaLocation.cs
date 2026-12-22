using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace MediaSorter.Core.Analysis;

public sealed partial record MediaLocation(double Latitude, double Longitude)
{
    private const int HeadBytes = 1 << 20;
    private const int MaxTextBytes = 128;

    private static readonly string[] Keys = ["\u00A9xyz", "com.apple.quicktime.location.ISO6709", "LOCATION", "location"];

    public static MediaLocation? Read(string path, FileType type)
    {
        try
        {
            return type.Kind switch
            {
                MediaKind.Photo => FromPhoto(path),
                MediaKind.Video when type.IsIsoBmff => FromMovie(MovieHeader.Read(path)),
                MediaKind.Video => FromText(FileHead.Read(path, HeadBytes)),
                _ => null
            };
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static MediaLocation? FromPhoto(string path) =>
        PhotoMetadata.Read(path).OfType<GpsDirectory>().Select(d => d.GetGeoLocation()).FirstOrDefault(g => g is { IsZero: false }) is { } found
            ? new MediaLocation(found.Latitude, found.Longitude)
            : null;

    private static MediaLocation? FromMovie(ReadOnlySpan<byte> header) => FromText(header) ?? FromLocationBox(header);

    private static MediaLocation? FromText(ReadOnlySpan<byte> data)
    {
        foreach (var key in Keys)
        {
            if (FromText(data, Encoding.Latin1.GetBytes(key)) is { } plain)
                return plain;
            if (FromText(data, Encoding.Unicode.GetBytes(key)) is { } wide)
                return wide;
        }
        return null;
    }

    private static MediaLocation? FromText(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        int at = data.IndexOf(key);
        if (at < 0)
            return null;
        if (key.SequenceEqual("com.apple.quicktime.location.ISO6709"u8))
            return Parse(Encoding.Latin1.GetString(data[at..]));
        var after = data.Slice(at + key.Length, Math.Min(MaxTextBytes, data.Length - at - key.Length));
        return Parse(Encoding.Latin1.GetString(after).Replace("\0", ""));
    }

    private static MediaLocation? Parse(string text)
    {
        var match = Iso6709().Match(text);
        return match.Success ? Checked(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
    }

    private static MediaLocation? FromLocationBox(ReadOnlySpan<byte> header)
    {
        const int flagsAndLanguage = 6, role = 1;
        int at = header.IndexOf("loci"u8);
        if (at < 0 || at + 4 + flagsAndLanguage >= header.Length)
            return null;
        var body = header[(at + 4 + flagsAndLanguage)..];
        int nameEnd = body.IndexOf((byte)0);
        if (nameEnd < 0 || nameEnd + 1 + role + 8 > body.Length)
            return null;
        var numbers = body[(nameEnd + 1 + role)..];
        return Checked(Fixed(numbers[4..]), Fixed(numbers));
    }

    private static double Fixed(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data) / 65536.0;

    private static MediaLocation? Checked(double latitude, double longitude) =>
        Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180 && (latitude, longitude) != (0, 0) ? new MediaLocation(latitude, longitude) : null;

    [GeneratedRegex(@"([+-]\d{1,2}(?:\.\d+)?)([+-]\d{1,3}(?:\.\d+)?)(?:[+-]\d+(?:\.\d+)?)?/?")]
    private static partial Regex Iso6709();
}
