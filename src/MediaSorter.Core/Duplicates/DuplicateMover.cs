using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static class DuplicateMover
{
    internal const string ChangedSinceScan = "it or the kept copy changed since the scan; scan again";

    public static async Task<ExecutionResult> MoveAsync(IReadOnlyList<DuplicateMove> moves, string targetRoot, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        RequireSeparateKeepers(moves);

        var folder = Path.Combine(Path.GetFullPath(targetRoot), Planner.DuplicatesFolder);
        var pending = moves.Select(m => new PendingMove(
            m.File.Path,
            Path.Combine(folder, Path.GetRelativePath(m.File.Root, m.File.Path)),
            () => m.File.IsUnchanged() && m.Kept.IsUnchanged() ? null : ChangedSinceScan)).ToList();
        return await Executor.MoveJournaledAsync(pending, targetRoot, "duplicates", "Moving", progress, ct).ConfigureAwait(false);
    }

    internal static void RequireSeparateKeepers(IReadOnlyList<DuplicateMove> moves)
    {
        var leaving = moves.Select(m => m.File.Path).ToHashSet(PathRules.Comparer);
        if (moves.FirstOrDefault(m => leaving.Contains(m.Kept.Path)) is { } conflict)
            throw new ArgumentException($"{conflict.Kept.Path} is both kept and removed.", nameof(moves));
    }
}
