using System.Globalization;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Duplicates;

public sealed partial record VideoTraces(PhotoOrigin Origin, bool HasLocation, DateTime? TakenAtUtc)
{
    public static VideoTraces Read(string path, VideoInfo video)
    {
        var tags = video.Tags;
        bool hasLocation = tags.Keys.Any(k => k.StartsWith("location", StringComparison.OrdinalIgnoreCase) || k.StartsWith("com.apple.quicktime.location.ISO6709", StringComparison.OrdinalIgnoreCase));
        var taken = Tag(tags, "com.apple.quicktime.creationdate") ?? Tag(tags, "creation_time");
        DateTime? takenAt = DateTimeOffset.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year > 1970 ? at.UtcDateTime : null;
        return new VideoTraces(FindOrigin(Path.GetFileNameWithoutExtension(path), tags), hasLocation, takenAt);
    }

    private static PhotoOrigin FindOrigin(string name, IReadOnlyDictionary<string, string> tags)
    {
        if (PhotoTraces.IsUpscaleName(name))
            return PhotoOrigin.Upscaled;
        var programs = string.Join(' ', new[] { "encoder", "software", "com.apple.quicktime.software", "handler_name", "comment" }.Select(k => Tag(tags, k)));
        var make = Tag(tags, "com.apple.quicktime.make") ?? Tag(tags, "make") ?? Tag(tags, "com.android.manufacturer");
        var model = Tag(tags, "com.apple.quicktime.model") ?? Tag(tags, "model") ?? Tag(tags, "com.android.model");
        if (EditorName().IsMatch(programs) || PhotoTraces.IsAppleEdit(make, name))
            return PhotoOrigin.Edited;
        if (ConverterName().IsMatch(programs))
            return PhotoOrigin.Converted;
        if (make is not null && model is not null)
            return PhotoOrigin.Camera;
        if (ClutterDetector.FromPath(name) == ClutterKind.WhatsApp)
            return PhotoOrigin.WhatsApp;
        return make is not null || model is not null || tags.ContainsKey("com.android.version") ? PhotoOrigin.PartialCameraInfo : PhotoOrigin.Unknown;
    }

    private static string? Tag(IReadOnlyDictionary<string, string> tags, string name) => tags.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    [GeneratedRegex(@"premiere|after effects|davinci|resolve|capcut|inshot|imovie|final cut|kdenlive|shotcut|vegas|filmora|kinemaster|vivavideo|movie maker|clipchamp", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditorName();

    [GeneratedRegex(@"\bLav[fc]\d|handbrake|x26[45]|mencoder|any video converter|format factory", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConverterName();
}
