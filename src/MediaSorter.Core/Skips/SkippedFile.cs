using System.Text.Json.Serialization;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Skips;

public sealed record SkippedFile(string Path, FileType Type, SkipStep Step, SkipReason Reason, string? Detail = null)
{
    public bool IsFolder { get; init; }

    [JsonIgnore]
    public string Format => IsFolder ? "folder"
        : Type.Kind != MediaKind.Unknown ? Type.Format
        : MediaNames.ExtensionOf(Path) is { } extension ? $"unrecognised {extension}"
        : "unrecognised";

    public static SkippedFile From(string path, SkipStep step, Exception error, FileType? type = null)
    {
        var reason = SkipReasons.Of(error);
        return new SkippedFile(path, type ?? TypeOf(path), step, reason, reason is SkipReason.Unexpected or SkipReason.CannotRead ? CodeOf(error) : null);
    }

    public static SkippedFile Folder(string path, SkipReason reason) => new(path, FileType.Unknown, SkipStep.Check, reason) { IsFolder = true };

    public string Explain() => $"Couldn't {Step.Describe($"this {Noun}")}: {Reason.Describe()}.";

    public override string ToString() => $"{Path}: {Explain()}{(Detail is null ? "" : $" [{Detail}]")}";

    private string Noun => IsFolder ? "folder" : Type.Kind switch
    {
        MediaKind.Photo => $"{Type.Format} photo",
        MediaKind.Video => $"{Type.Format} video",
        _ => MediaNames.ExtensionOf(Path) is { } extension ? $"{extension} file" : "file"
    };

    private static string CodeOf(Exception error) => $"{error.GetType().Name} 0x{error.HResult:X8}";

    private static FileType TypeOf(string path)
    {
        try
        {
            return FileTypeDetector.Detect(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileType.Unknown;
        }
    }
}
