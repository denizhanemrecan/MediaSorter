using MediaSorter.Core.Recovery;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Heif;
using MetadataExtractor.IO;

namespace MediaSorter.Core.Analysis;

internal static class PhotoMetadata
{
    private const int MaxExifBytes = 16 * 1024 * 1024;
    private const int OffsetField = 4;

    public static IReadOnlyList<MetadataExtractor.Directory> Read(string path) =>
        FileTypeDetector.Detect(path).Format switch
        {
            "JXL" => ReadJpegXl(path),
            "AVIF" => ReadAvif(path),
            _ => ImageMetadataReader.ReadMetadata(path)
        };

    private static IReadOnlyList<MetadataExtractor.Directory> ReadAvif(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return HeifMetadataReader.ReadMetadata(file);
    }

    private static IReadOnlyList<MetadataExtractor.Directory> ReadJpegXl(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var box = IsoBmff.ReadTopLevel(file).FirstOrDefault(b => b.Type == "Exif" && !b.IsTruncated);
        if (box is null || box.End - box.PayloadOffset is <= OffsetField or > MaxExifBytes)
            return [];
        var exif = new byte[box.End - box.PayloadOffset - OffsetField];
        file.Position = box.PayloadOffset + OffsetField;
        file.ReadExactly(exif);
        return new ExifReader().Extract(new ByteArrayReader(exif), 0);
    }
}
