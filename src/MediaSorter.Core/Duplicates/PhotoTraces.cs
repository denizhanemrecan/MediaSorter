using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Xmp;

namespace MediaSorter.Core.Duplicates;

public sealed partial record PhotoTraces(PhotoOrigin Origin, bool HasLocation)
{
    private static readonly TimeSpan SavedWithTheShot = TimeSpan.FromMinutes(1);

    public static PhotoTraces Read(string path, FileType type)
    {
        IReadOnlyList<MetadataExtractor.Directory> metadata;
        try
        {
            metadata = ImageMetadataReader.ReadMetadata(path);
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException or UnauthorizedAccessException)
        {
            metadata = [];
        }
        bool hasLocation = metadata.OfType<GpsDirectory>().Any(d => d.GetGeoLocation() is { IsZero: false });
        return new PhotoTraces(FindOrigin(Path.GetFileNameWithoutExtension(path), type, metadata), hasLocation);
    }

    private static PhotoOrigin FindOrigin(string name, FileType type, IReadOnlyList<MetadataExtractor.Directory> metadata)
    {
        if (IsUpscaleName(name))
            return PhotoOrigin.Upscaled;

        var main = metadata.OfType<ExifIfd0Directory>().ToList();
        var shot = metadata.OfType<ExifSubIfdDirectory>().ToList();
        var make = main.Select(d => d.GetString(ExifDirectoryBase.TagMake)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        bool hasModel = main.Any(d => !string.IsNullOrWhiteSpace(d.GetString(ExifDirectoryBase.TagModel)));

        if (WasSavedByEditor(main, metadata) || WasSavedAfterTheShot(main, shot) || IsAppleEdit(make, name))
            return PhotoOrigin.Edited;
        if (RawPhoto.IsRaw(type))
            return PhotoOrigin.Camera;
        if (make is not null && hasModel)
            return HasMakerNote(shot, metadata) && (type.Format != "JPEG" || metadata.OfType<ExifThumbnailDirectory>().Any())
                ? PhotoOrigin.Camera
                : PhotoOrigin.PartialCameraInfo;
        return ClutterDetector.FromPath(name) == ClutterKind.WhatsApp ? PhotoOrigin.WhatsApp : PhotoOrigin.Unknown;
    }

    internal static bool IsUpscaleName(string name) => UpscaleName().IsMatch(name);

    private static bool WasSavedByEditor(List<ExifIfd0Directory> main, IReadOnlyList<MetadataExtractor.Directory> metadata) =>
        main.Select(d => d.GetString(ExifDirectoryBase.TagSoftware))
            .Concat(metadata.OfType<XmpDirectory>().SelectMany(d => d.GetXmpProperties())
                .Where(p => p.Key.Equals("xmp:CreatorTool", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Value))
            .Any(software => software is not null && EditorName().IsMatch(software));

    private static bool WasSavedAfterTheShot(List<ExifIfd0Directory> main, List<ExifSubIfdDirectory> shot)
    {
        foreach (var saved in main)
            foreach (var taken in shot)
                if (saved.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var savedAt)
                    && taken.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var takenAt)
                    && savedAt - takenAt > SavedWithTheShot)
                    return true;
        return false;
    }

    internal static bool IsAppleEdit(string? make, string name) =>
        string.Equals(make?.Trim(), "Apple", StringComparison.OrdinalIgnoreCase) && AppleEditName().IsMatch(name);

    private static bool HasMakerNote(List<ExifSubIfdDirectory> shot, IReadOnlyList<MetadataExtractor.Directory> metadata) =>
        shot.Any(d => d.ContainsTag(ExifDirectoryBase.TagMakernote))
        || metadata.Any(d => d.GetType().Namespace == "MetadataExtractor.Formats.Exif.Makernotes");

    [GeneratedRegex(@"photoshop|lightroom|snapseed|gimp|picasa|photo gallery|paint|pixelmator|affinity|capture one|darktable|rawtherapee|vsco|facetune|picsart|instagram|photoscape|acdsee|xnview|irfanview|luminar|canva|meitu|remini|topaz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditorName();

    [GeneratedRegex(@"^IMG_E\d{4}(?!\d)")]
    private static partial Regex AppleEditName();

    [GeneratedRegex(@"[-_ ](enhanced|upscaled?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UpscaleName();
}
