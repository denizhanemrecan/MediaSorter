using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static class DuplicateMover
{
    public static async Task<ExecutionResult> MoveAsync(IReadOnlyList<DuplicateMove> moves, string targetRoot, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var moving = moves.Select(m => m.File.Path).ToHashSet(PathRules.Comparer);
        if (moves.FirstOrDefault(m => moving.Contains(m.Kept.Path)) is { } conflict)
            throw new ArgumentException($"{conflict.Kept.Path} is both kept and moved.", nameof(moves));

        var folder = Path.Combine(Path.GetFullPath(targetRoot), Planner.DuplicatesFolder);
        var pending = moves.Select(m => new PendingMove(
            m.File.Path,
            Path.Combine(folder, Path.GetRelativePath(m.File.Root, m.File.Path)),
            () => IsUnchanged(m.File) && IsUnchanged(m.Kept) ? null : "it or the kept copy changed since the scan; scan again")).ToList();
        return await Executor.MoveJournaledAsync(pending, targetRoot, "duplicates", "Moving", progress, ct).ConfigureAwait(false);
    }

    private static bool IsUnchanged(DuplicateFile file)
    {
        var info = new FileInfo(file.Path);
        return info.Exists && info.Length == file.Size && info.LastWriteTimeUtc == file.ModifiedUtc;
    }
}
