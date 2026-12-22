using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Skips;

public sealed record SkipGroup(SkipStep Step, SkipReason Reason, IReadOnlyList<SkippedFile> Files)
{
    public string Explain() => Files.Count == 1
        ? Files[0].Explain()
        : $"Couldn't {Step.Describe($"{Files.Count:N0} {Noun}")}: {Reason.Describe()}.";

    public string Formats => string.Join(", ", Files.GroupBy(f => f.Format)
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Count():N0} {g.Key}"));

    public static IReadOnlyList<SkipGroup> Of(IEnumerable<SkippedFile> files) => files
        .GroupBy(f => (f.Step, f.Reason, f.IsFolder))
        .Select(g => new SkipGroup(g.Key.Step, g.Key.Reason, g.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()))
        .OrderByDescending(g => g.Files.Count).ThenBy(g => g.Step).ThenBy(g => g.Reason)
        .ToList();

    private string Noun => Files[0].IsFolder ? "folders"
        : Files.All(f => f.Type.Kind == MediaKind.Photo) ? "photos"
        : Files.All(f => f.Type.Kind == MediaKind.Video) ? "videos"
        : "files";
}
