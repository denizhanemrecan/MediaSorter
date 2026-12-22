using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Duplicates;

public enum DuplicateKind
{
    Exact,
    SamePixels,
    Similar
}

public sealed record DuplicateOptions
{
    public required IReadOnlyList<string> Sources { get; init; }
    public required string TargetRoot { get; init; }
    public bool FindSimilar { get; init; } = true;
    public int MaxParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public string? FfmpegDirectory { get; init; }
}

public sealed record DuplicateFile(string Path, string Root, long Size, DateTime ModifiedUtc, FileType Type,
    int Width = 0, int Height = 0, bool IsDamaged = false, double Similarity = 1,
    bool HasCaptureDate = false, bool HasLocation = false, PhotoOrigin Origin = PhotoOrigin.Unknown)
{
    public PhotoMakeup? Makeup { get; init; }
    public VideoInfo? Video { get; init; }
    public IReadOnlyList<string> SavedFrom { get; init; } = [];

    public bool HoldsLessThan(DuplicateFile other) =>
        Video is { } video && other.Video is { } otherVideo
            ? video.IsShorterThan(otherVideo)
            : Makeup is { } makeup && other.Makeup is { } otherMakeup && makeup.Pages < otherMakeup.Pages;

    public bool WasSavedFrom(DuplicateFile other) => SavedFrom.Contains(other.Path);

    internal bool IsUnchanged()
    {
        var info = new FileInfo(Path);
        return info.Exists && info.Length == Size && info.LastWriteTimeUtc == ModifiedUtc;
    }
}

public sealed record DuplicateGroup(DuplicateKind Kind, DuplicateFile Keep, IReadOnlyList<DuplicateFile> Extras)
{
    public OriginalVerdict? Verdict { get; init; }
    public long ExtraBytes => Extras.Sum(f => f.Size);
    public IEnumerable<DuplicateMove> Moves => Extras.Select(f => new DuplicateMove(f, Keep));
}

public sealed record DuplicateMove(DuplicateFile File, DuplicateFile Kept);

public sealed record DuplicateReport(IReadOnlyList<DuplicateGroup> Exact, IReadOnlyList<DuplicateGroup> Similar, int FilesScanned,
    string? SimilarSkippedReason = null)
{
    public IReadOnlyList<DuplicateGroup> SamePixels { get; init; } = [];
    public IReadOnlyDictionary<string, int> OnlyCheckedForIdentical { get; init; } = new Dictionary<string, int>();

    public string DescribeOnlyCheckedForIdentical() =>
        string.Join(", ", OnlyCheckedForIdentical.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Value:N0} {p.Key}"));
}
