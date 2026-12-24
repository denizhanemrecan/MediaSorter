using MediaSorter.Core.Analysis;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;
using System.Globalization;
using System.Text;

namespace MediaSorter.Core.Planning;

public sealed record ExecutionResult(int Succeeded, IReadOnlyList<SkippedFile> Skipped, string JournalPath)
{
    public int Failed => Skipped.Count;
}

internal sealed record VerifiedCopy(string Source, string Destination, string Hash, string JournalPath);

internal sealed record PendingCopy(string Source, string Destination, FileType Type);

internal sealed record PendingMove(string Source, string Destination, SkipStep Step, Func<SkipReason?>? Refuse = null);

public static class Executor
{
    internal const string TargetLock = "target";

    internal const string InboxJournal = "inbox";
    internal const string UndoneExtension = ".undone";

    public static Task<ExecutionResult> ExecuteAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct) =>
        ExecuteAsync(plan, progress, ct, onVerifiedCopy: null);

    internal static async Task<ExecutionResult> ExecuteAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct, Action<VerifiedCopy>? onVerifiedCopy)
    {
        var actionable = plan.Items.Where(i => i.IsActionable).ToList();
        var stateDir = Path.Combine(Path.GetFullPath(plan.Options.TargetRoot), Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        var journalPath = NewJournalPath(stateDir);

        int ok = 0;
        var skipped = new List<SkippedFile>();
        await using var journal = new StreamWriter(journalPath, append: false, Encoding.UTF8);

        for (int i = 0; i < actionable.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = actionable[i];
            progress?.Report(new ProgressInfo(item.Action == PlanAction.Move ? "Moving" : "Copying", i, actionable.Count, item.SourcePath));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                string? verifiedHash = null;
                if (item.Action == PlanAction.Move)
                {
                    await VerifiedMove.MoveAsync(item.SourcePath, item.Destination!, ct).ConfigureAwait(false);
                }
                else if (onVerifiedCopy is not null)
                {
                    verifiedHash = await VerifiedMove.CopyAsync(item.SourcePath, item.Destination!, ct).ConfigureAwait(false);
                }
                else
                {
                    await CopyAsync(item.SourcePath, item.Destination!, ct).ConfigureAwait(false);
                }
                await journal.WriteLineAsync(new JournalEntry(item.Action == PlanAction.Move ? JournalEntry.Move : JournalEntry.Copy, item.SourcePath, item.Destination!).Format()).ConfigureAwait(false);
                await journal.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                if (verifiedHash is not null)
                    onVerifiedCopy!(new VerifiedCopy(item.SourcePath, item.Destination!, verifiedHash, journalPath));
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(item.SourcePath, item.Action == PlanAction.Move ? SkipStep.Move : SkipStep.Copy, ex, item.Media.Type));
            }
        }

        progress?.Report(new ProgressInfo("Done", actionable.Count, actionable.Count));
        return new ExecutionResult(ok, skipped, journalPath);
    }

    public static async Task<ExecutionResult> FixExtensionsInPlaceAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var targets = plan.With(Analysis.Defect.WrongExtension).ToList();
        var moves = targets.Select(t => new PendingMove(t.SourcePath, Path.ChangeExtension(t.SourcePath, t.Media.Type.Extension), SkipStep.Rename)).ToList();
        return await MoveJournaledAsync(moves, plan.Options.TargetRoot, "rename", "Renaming", progress, ct).ConfigureAwait(false);
    }

    internal static async Task<ExecutionResult> MoveJournaledAsync(IReadOnlyList<PendingMove> moves, string targetRoot, string journalSuffix, string stage,
        IProgress<ProgressInfo>? progress, CancellationToken ct, string? stagingDirectory = null)
    {
        var stateDir = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        var journalPath = NewJournalPath(stateDir, "-" + journalSuffix);

        int ok = 0;
        var skipped = new List<SkippedFile>();
        await using var journal = new StreamWriter(journalPath, append: false, Encoding.UTF8);
        for (int i = 0; i < moves.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = moves[i].Source;
            progress?.Report(new ProgressInfo(stage, i, moves.Count, source));
            try
            {
                if (moves[i].Refuse?.Invoke() is { } reason)
                    throw new SkipException(reason);
                var destination = FreePath.For(moves[i].Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await VerifiedMove.MoveAsync(source, destination, ct, stagingDirectory).ConfigureAwait(false);
                await journal.WriteLineAsync(new JournalEntry(JournalEntry.Move, source, destination).Format()).ConfigureAwait(false);
                await journal.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(source, moves[i].Step, ex));
            }
        }
        progress?.Report(new ProgressInfo("Done", moves.Count, moves.Count));
        return new ExecutionResult(ok, skipped, journalPath);
    }

    internal static async Task<ExecutionResult> CopyJournaledAsync(IReadOnlyList<PendingCopy> copies, string targetRoot, string journalSuffix, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var stateDir = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        using var runLock = RunLock.Acquire(stateDir, TargetLock);
        var journalPath = NewJournalPath(stateDir, "-" + journalSuffix);

        int ok = 0;
        var skipped = new List<SkippedFile>();
        await using var journal = new StreamWriter(journalPath, append: false, Encoding.UTF8);
        for (int i = 0; i < copies.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (source, desired, type) = copies[i];
            progress?.Report(new ProgressInfo("Copying", i, copies.Count, source));
            try
            {
                var destination = FreePath.For(desired);
                await VerifiedMove.CopyAsync(source, destination, ct).ConfigureAwait(false);
                await journal.WriteLineAsync(new JournalEntry(JournalEntry.Copy, source, destination).Format()).ConfigureAwait(false);
                await journal.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(source, SkipStep.Copy, ex, type));
            }
        }
        progress?.Report(new ProgressInfo("Done", copies.Count, copies.Count));
        return new ExecutionResult(ok, skipped, journalPath);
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
        var skipped = new List<SkippedFile>();
        for (int i = 0; i < lines.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (JournalEntry.Parse(lines[i]) is not var (op, src, dst))
                continue;
            progress?.Report(new ProgressInfo("Undoing", i, lines.Count, dst));
            try
            {
                if (op == JournalEntry.Move)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(src)!);
                    await VerifiedMove.MoveAsync(dst, src, ct).ConfigureAwait(false);
                    putBack.Add(src);
                }
                else if (File.Exists(dst))
                {
                    if (!OriginalIsIntact(src, dst))
                        throw new SkipException(SkipReason.KeptOriginalChanged);
                    File.Delete(dst);
                }
                DeleteEmptyParents(Path.GetDirectoryName(dst)!, targetRoot);
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(dst, SkipStep.Undo, ex));
            }
        }
        if (isInbox)
            InboxState.HoldUndone(targetRoot, putBack);
        if (skipped.Count == 0)
            File.Move(journalPath, journalPath + UndoneExtension, overwrite: true);
        return new ExecutionResult(ok, skipped, journalPath);
    }

    public static string? LatestJournal(string targetRoot, bool inbox = false)
    {
        var dir = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "journal-*.tsv").Where(f => IsInboxJournal(f) == inbox).OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault()
            : null;
    }

    private static string NewJournalPath(string stateDirectory, string suffix = "")
    {
        for (var at = DateTime.Now; ; at = at.AddMilliseconds(1))
        {
            var name = $"journal-{at.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture)}";
            if (!Directory.EnumerateFiles(stateDirectory, name + "*").Any())
                return Path.Combine(stateDirectory, name + suffix + ".tsv");
        }
    }

    private static bool OriginalIsIntact(string original, string copy)
    {
        var info = new FileInfo(original);
        return info.Exists && info.Length == new FileInfo(copy).Length;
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
                   && dir.StartsWith(stopAt, PathRules.Comparison)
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
