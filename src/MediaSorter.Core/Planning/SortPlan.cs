using MediaSorter.Core.Analysis;
using MediaSorter.Core.Places;
using MediaSorter.Core.Skips;

namespace MediaSorter.Core.Planning;

public enum PlanAction
{
    Copy,
    Move,
    SkipDuplicate,
    SkipUnknown,
    SkipJunk,
    SkipError
}

public enum PlanCategory
{
    Gallery,
    SetAside,
    Broken,
    Junk,
    Other,
    None
}

public sealed record MediaInfo(string Path, long Size, FileType Type, ResolvedDate Date, HealthReport Health, string? Error = null,
    Defect Defect = Defect.None, int EmbeddedJpegs = 0, ClutterKind Clutter = ClutterKind.None)
{
    public SkippedFile? Skip { get; init; }
    public Place? Place { get; init; }

    public MediaInfo Located() => Place is not null || Error is not null || Type.Kind == MediaKind.Unknown || Health.IsBroken
        ? this
        : this with { Place = Place.Of(Path, Type) };
}

public sealed record PlanItem(MediaInfo Media, PlanAction Action, PlanCategory Category, string? Destination, string Note)
{
    public bool IsActionable => Action is PlanAction.Copy or PlanAction.Move;
    public string SourcePath => Media.Path;
    public bool IsUnrecognisedMedia => Action == PlanAction.SkipUnknown && MediaNames.LooksLikeMedia(SourcePath);

    public SkippedFile? Skip => IsUnrecognisedMedia
        ? new SkippedFile(SourcePath, FileType.Unknown, SkipStep.Check, SkipReason.UnknownFormat)
        : Media.Skip;
}

public sealed class SortPlan
{
    public required SortOptions Options { get; init; }
    public required IReadOnlyList<PlanItem> Items { get; init; }

    public IReadOnlyList<SkippedFile> SkippedInScan { get; init; } = [];

    public IEnumerable<SkippedFile> Skipped => Items.Select(i => i.Skip).OfType<SkippedFile>().Concat(SkippedInScan);
    public int Count(PlanCategory category) => Items.Count(i => i.IsActionable && i.Category == category);
    public int Count(PlanAction action) => Items.Count(i => i.Action == action);
    public IEnumerable<(FileType Type, Place Place)> Places => Items
        .Where(i => i.IsActionable && i.Category is PlanCategory.Gallery or PlanCategory.SetAside)
        .Where(i => i.Media.Place is not null)
        .Select(i => (i.Media.Type, i.Media.Place!));
    public long ActionableBytes => Items.Where(i => i.IsActionable).Sum(i => i.Media.Size);
    public IEnumerable<PlanItem> Broken => Items.Where(i => i.Category == PlanCategory.Broken);
    public IEnumerable<PlanItem> With(Defect defect) => Items.Where(i => i.Media.Defect == defect);
    public int Count(Defect defect) => Items.Count(i => i.Media.Defect == defect);
}

public readonly record struct ProgressInfo(string Stage, int Done, int Total, string? Current = null)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}
