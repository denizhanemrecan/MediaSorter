using MediaSorter.Core.Inbox;
using MediaSorter.Core.Tools;
using System.Globalization;
using System.Text;

namespace MediaSorter.Core.Planning;

public sealed record ExecutionResult(int Succeeded, int Failed, IReadOnlyList<string> Errors, string JournalPath);

internal sealed record PendingMove(string Source, string Destination, Func<string?>? Refuse = null);

public static class Executor
{
    private const string CopyOp = "copy";
    private const string MoveOp = "move";
    private const string TargetLock = "target";

    internal const string InboxJournal = "inbox";

    public static async Task<ExecutionResult> ExecuteAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var actionable = plan.Items.Where(i => i.IsActionable).ToList();
        var stateDir = Path.Combine(Path.GetFullPath(plan.Options.TargetRoot), Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        var journalPath = Path.Combine(stateDir, $"journal-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.tsv");

        int ok = 0;
        var errors = new List<string>();
        await using var journal = new StreamWriter(journalPath, append: false, Encoding.UTF8);

        for (int i = 0; i < actionable.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = actionable[i];
            progress?.Report(new ProgressInfo(item.Action == PlanAction.Move ? "Moving" : "Copying", i, actionable.Count, item.SourcePath));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                if (item.Action == PlanAction.Move)
                {
                    await VerifiedMove.MoveAsync(item.SourcePath, item.Destination!, ct).ConfigureAwait(false);
                }
                else
                {
                    await CopyAsync(item.SourcePath, item.Destination!, ct).ConfigureAwait(false);
                }
                await journal.WriteLineAsync($"{(item.Action == PlanAction.Move ? MoveOp : CopyOp)}\t{item.SourcePath}\t{item.Destination}").ConfigureAwait(false);
                await journal.FlushAsync(ct).ConfigureAwait(false);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{item.SourcePath}: {ex.Message}");
            }
        }

        progress?.Report(new ProgressInfo("Done", actionable.Count, actionable.Count));
        return new ExecutionResult(ok, errors.Count, errors, journalPath);
    }

    public static async Task<ExecutionResult> FixExtensionsInPlaceAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var targets = plan.With(Analysis.Defect.WrongExtension).ToList();
        var moves = targets.Select(t => new PendingMove(t.SourcePath, Path.ChangeExtension(t.SourcePath, t.Media.Type.Extension))).ToList();
        return await MoveJournaledAsync(moves, plan.Options.TargetRoot, "rename", "Renaming", progress, ct).ConfigureAwait(false);
    }

    internal static async Task<ExecutionResult> MoveJournaledAsync(IReadOnlyList<PendingMove> moves, string targetRoot, string journalSuffix, string stage,
        IProgress<ProgressInfo>? progress, CancellationToken ct, string? stagingDirectory = null)
    {
        var stateDir = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        var journalPath = Path.Combine(stateDir, $"journal-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{journalSuffix}.tsv");

        int ok = 0;
        var errors = new List<string>();
        await using var journal = new StreamWriter(journalPath, append: false, Encoding.UTF8);
        for (int i = 0; i < moves.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = moves[i].Source;
            progress?.Report(new ProgressInfo(stage, i, moves.Count, source));
            try
            {
                if (moves[i].Refuse?.Invoke() is { } reason)
                {
                    errors.Add($"{source}: {reason}");
                    continue;
                }
                var destination = FreePath.For(moves[i].Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await VerifiedMove.MoveAsync(source, destination, ct, stagingDirectory).ConfigureAwait(false);
                await journal.WriteLineAsync($"{MoveOp}\t{source}\t{destination}").ConfigureAwait(false);
                await journal.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{source}: {ex.Message}");
            }
        }
        progress?.Report(new ProgressInfo("Done", moves.Count, moves.Count));
        return new ExecutionResult(ok, errors.Count, errors, journalPath);
    }

    public static async Task<ExecutionResult> UndoAsync(string journalPath, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var targetRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(journalPath)))!;
        var stateDir = Path.Combine(targetRoot, Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        bool isInbox = IsInboxJournal(journalPath);
        using var inboxLock = isInbox ? InboxSorter.LockForUndo(stateDir) : null;
        var putBack = new List<string>();
        var lines = (await File.ReadAllLinesAsync(journalPath, ct).ConfigureAwait(false)).ToList();
        lines.Reverse();
        int ok = 0;
        var errors = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var parts = lines[i].Split('\t');
            if (parts.Length != 3)
                continue;
            var (op, src, dst) = (parts[0], parts[1], parts[2]);
            progress?.Report(new ProgressInfo("Undoing", i, lines.Count, dst));
            try
            {
                if (op == MoveOp)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(src)!);
                    await VerifiedMove.MoveAsync(dst, src, ct).ConfigureAwait(false);
                    putBack.Add(src);
                }
                else if (File.Exists(dst))
                {
                    File.Delete(dst);
                }
                DeleteEmptyParents(Path.GetDirectoryName(dst)!, targetRoot);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{dst}: {ex.Message}");
            }
        }
        if (isInbox)
            InboxState.HoldUndone(targetRoot, putBack);
        if (errors.Count == 0)
            File.Move(journalPath, journalPath + ".undone", overwrite: true);
        return new ExecutionResult(ok, errors.Count, errors, journalPath);
    }

    public static string? LatestJournal(string targetRoot, bool inbox = false)
    {
        var dir = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "journal-*.tsv").Where(f => IsInboxJournal(f) == inbox).OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault()
            : null;
    }

    private static bool IsInboxJournal(string path) => path.EndsWith($"-{InboxJournal}.tsv", StringComparison.OrdinalIgnoreCase);

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        const int bufferSize = 1 << 20;
        bool created = false;
        try
        {
            await using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dst = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.Asynchronous))
            {
                created = true;
                await src.CopyToAsync(dst, bufferSize, ct).ConfigureAwait(false);
            }
            File.SetCreationTime(destination, File.GetCreationTime(source));
            File.SetLastWriteTime(destination, File.GetLastWriteTime(source));
        }
        catch
        {
            if (created)
                TryDelete(destination);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void DeleteEmptyParents(string dir, string stopAt)
    {
        try
        {
            while (dir.Length > stopAt.Length
                   && dir.StartsWith(stopAt, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(dir)
                   && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir)!;
            }
        }
        catch (IOException) { }
    }
}
