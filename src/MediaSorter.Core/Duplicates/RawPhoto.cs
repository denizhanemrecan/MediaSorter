using System.Buffers.Binary;
using System.Security.Cryptography;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Recovery;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace MediaSorter.Core.Duplicates;

public sealed record RawPhoto(byte[] Preview, int Orientation)
{
    private const int LargestPlausibleOrientation = 8;

    public static bool IsRaw(FileType type) => type.Format is "RAW" or "CR3";

    public static RawPhoto? Read(string path)
    {
        var data = File.ReadAllBytes(path);
        var preview = EmbeddedJpeg.Find(data)
            .OrderByDescending(j => (long)j.Width * j.Height)
            .Select(j => data.AsSpan(j.Offset, j.Length).ToArray())
            .FirstOrDefault(j => PhotoMakeup.ReadJpeg(j)?.Jpeg is not null);
        return preview is null ? null : new RawPhoto(preview, ReadOrientation(path));
    }

    public static string? HashSensorData(string path)
    {
        var data = File.ReadAllBytes(path);
        if (TiffLayout.ReadSensorPicture(data) is { } tiff)
            return tiff.HashPictures(data);
        return FindSensorBlock(data) is { } block ? Convert.ToHexString(SHA256.HashData(data.AsSpan(block.Offset, block.Length))) : null;
    }

    public static PhotoMakeup? ReadMakeup(byte[] data)
    {
        if (TiffLayout.ReadSensorPicture(data) is { } tiff)
            return new PhotoMakeup(tiff.PictureBytes, Math.Max(0, data.Length - tiff.PictureBytes - tiff.OtherImageBytes), tiff.OtherImageBytes, tiff.OtherImageBytes > 0 ? EmbeddedExtra.Picture : EmbeddedExtra.None);
        return FindSensorBlock(data) is { } block ? new PhotoMakeup(block.Length, data.Length - block.Length, 0, EmbeddedExtra.None) : null;
    }

    public static byte[] Turn(byte[] pixels, int side, int orientation)
    {
        var turned = new byte[pixels.Length];
        int last = side - 1;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                var (fromX, fromY) = orientation switch
                {
                    2 => (last - x, y),
                    3 => (last - x, last - y),
                    4 => (x, last - y),
                    5 => (y, x),
                    6 => (y, last - x),
                    7 => (last - y, last - x),
                    8 => (last - y, x),
                    _ => (x, y)
                };
                turned[y * side + x] = pixels[fromY * side + fromX];
            }
        return turned;
    }

    private static (int Offset, int Length)? FindSensorBlock(byte[] data)
    {
        long offset = 0, length = 0;
        if (data.Length > 108 && data.AsSpan().StartsWith("FUJIFILMCCD-RAW"u8))
        {
            offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(100));
            length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(104));
        }
        else if (IsoBmff.ReadTopLevel(data).Where(b => b is { Type: "mdat", IsTruncated: false }).MaxBy(b => b.Size) is { } media)
        {
            offset = media.PayloadOffset;
            length = media.Size - media.HeaderSize;
        }
        return offset > 0 && length > 0 && offset + length <= data.Length ? ((int)offset, (int)length) : null;
    }

    private static int ReadOrientation(string path)
    {
        try
        {
            var values = ImageMetadataReader.ReadMetadata(path).OfType<ExifDirectoryBase>()
                .Select(d => d.TryGetInt32(ExifDirectoryBase.TagOrientation, out int value) ? value : 0);
            return values.FirstOrDefault(v => v is >= 1 and <= LargestPlausibleOrientation, 1);
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException)
        {
            return 1;
        }
    }
}
