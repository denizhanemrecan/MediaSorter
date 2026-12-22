using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

public sealed record InboxResult(int Sorted = 0, int Duplicates = 0, int Broken = 0, int Waiting = 0, int Damaged = 0, int LeftAlone = 0,
    IReadOnlyList<string>? Errors = null, string? Problem = null, int SetAside = 0)
{
    public int Moved => Sorted + Duplicates + Broken + SetAside;
}

public static class InboxSorter
{
    public static readonly TimeSpan BackgroundSettle = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan InteractiveSettle = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DamagedGrace = TimeSpan.FromHours(24);
    private const int MaxFilesPerRun = 2000;
    private const string LockName = "inbox";
    private const string StagingFolder = "incoming";

    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly string[] PartialExtensions =
        [".tmp", ".part", ".partial", ".crdownload", ".download", ".filepart", ".opdownload", ".!ut", VerifiedMove.PartialExtension];

    public static async Task<InboxResult> RunAsync(InboxJob job, TimeSpan settle, bool waitForSettle, int maxParallelism,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (job.Validate() is { } problem)
            return new InboxResult(Problem: problem);

        var target = Path.GetFullPath(job.TargetRoot);
        var stateDirectory = Path.Combine(target, Planner.StateFolder);
        using var runLock = RunLock.TryAcquire(stateDirectory, LockName);
        if (runLock is null)
            return new InboxResult(Problem: "Another inbox run is still working.");

        progress?.Report(new ProgressInfo("Scanning", 0, 0));
        var before = InboxState.Load(stateDirectory);
        var entries = Observe(job.Inbox, before, ct);
        if (waitForSettle && entries.Values.Any(e => e.Hold == InboxHold.Arriving && !IsOlderThan(e, settle)))
        {
            await Task.Delay(settle, ct).ConfigureAwait(false);
            entries = Observe(job.Inbox, entries, ct);
        }

        var ready = entries
            .Where(e => e.Value.Size > 0 && e.Value.Hold switch
            {
                InboxHold.Arriving => IsOlderThan(e.Value, settle),
                InboxHold.Damaged => IsOlderThan(e.Value, DamagedGrace),
                _ => false
            })
            .Select(e => e.Key)
            .Where(IsReleased)
            .Take(MaxFilesPerRun)
            .ToList();

        var outcome = new InboxResult();
        try
        {
            if (ready.Count > 0)
                outcome = await SortAsync(job, target, stateDirectory, ready, entries, maxParallelism, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            if (entries.Count != before.Count || entries.Any(e => !before.TryGetValue(e.Key, out var old) || old != e.Value))
                InboxState.Save(stateDirectory, entries);
        }

        return outcome with
        {
            Waiting = entries.Values.Count(e => e.Hold == InboxHold.Arriving),
            Damaged = entries.Values.Count(e => e.Hold == InboxHold.Damaged),
            LeftAlone = entries.Values.Count(e => e.Hold is InboxHold.NotMedia or InboxHold.Undone)
        };
    }

    public static int CountFiles(string inbox, CancellationToken ct) => Enumerate(inbox, ct).Count();

    private static async Task<InboxResult> SortAsync(InboxJob job, string target, string stateDirectory, List<string> ready, Dictionary<string, InboxEntry> entries,
        int maxParallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var staging = Path.Combine(stateDirectory, StagingFolder);
        ClearStaging(staging);

        var plan = await new Planner().BuildAsync(new SortOptions
        {
            Sources = ready,
            TargetRoot = target,
            Template = LayoutTemplate.KindFirst,
            Naming = job.Naming,
            DetectClutter = job.SetAside.Count > 0,
            DetectBlur = job.SetAside.Contains(ClutterKind.Blurry),
            SetAside = job.SetAside,
            Move = true,
            MaxParallelism = maxParallelism
        }, progress, ct).ConfigureAwait(false);

        var moves = new List<PendingMove>();
        var kinds = new Dictionary<string, PlanItem>(PathRules.Comparer);
        var errors = new List<string>();
        foreach (var item in plan.Items)
        {
            var path = item.SourcePath;
            if (!entries.TryGetValue(path, out var entry))
                continue;
            switch (item.Action)
            {
                case PlanAction.SkipError:
                    errors.Add($"{path}: {item.Note}");
                    continue;
                case PlanAction.SkipUnknown:
                    entries[path] = entry with { Hold = InboxHold.NotMedia, SinceUtc = DateTime.UtcNow };
                    continue;
                case PlanAction.Move when item.Category is PlanCategory.Broken or PlanCategory.Junk && entry.Hold != InboxHold.Damaged:
                    entries[path] = entry with { Hold = InboxHold.Damaged, SinceUtc = DateTime.UtcNow };
                    continue;
            }
            var destination = item.Action == PlanAction.SkipDuplicate
                ? Path.Combine(target, Planner.DuplicatesFolder, Path.GetFileName(path))
                : item.Destination!;
            kinds[path] = item;
            moves.Add(new PendingMove(path, destination, () => IsUnchanged(path, entry) && IsReleased(path) ? null : "it changed while it was being checked; it will be tried again"));
        }
        if (moves.Count == 0)
            return new InboxResult(Errors: errors);

        var result = await Executor.MoveJournaledAsync(moves, target, Executor.InboxJournal, "Moving", progress, ct, staging).ConfigureAwait(false);
        errors.AddRange(result.Errors);

        var moved = kinds.Where(k => !File.Exists(k.Key)).Select(k => k.Value).ToList();
        foreach (var item in moved)
            entries.Remove(item.SourcePath);
        int duplicates = moved.Count(i => i.Action == PlanAction.SkipDuplicate);
        int sorted = moved.Count(i => i.IsActionable && i.Category == PlanCategory.Gallery);
        int setAside = moved.Count(i => i.Category == PlanCategory.SetAside && i.IsActionable);
        return new InboxResult(sorted, duplicates, moved.Count - sorted - duplicates - setAside, Errors: errors, SetAside: setAside);
    }

    private static Dictionary<string, InboxEntry> Observe(string inbox, Dictionary<string, InboxEntry> known, CancellationToken ct)
    {
        var entries = new Dictionary<string, InboxEntry>(PathRules.Comparer);
        foreach (var file in Enumerate(inbox, ct))
            entries[file.FullName] = known.TryGetValue(file.FullName, out var old) && old.Size == file.Length && old.ModifiedUtc == file.LastWriteTimeUtc
                ? old
                : new InboxEntry(file.Length, file.LastWriteTimeUtc, DateTime.UtcNow, InboxHold.Arriving);
        return entries;
    }

    private static IEnumerable<FileInfo> Enumerate(string inbox, CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(Path.GetFullPath(inbox))]);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.StartsWith('.') || (entry.Attributes & OnlineOnly) != 0)
                    continue;
                if (entry is DirectoryInfo sub)
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0)
                        pending.Push(sub);
                }
                else if (entry is FileInfo { LinkTarget: null } file && !entry.Name.StartsWith('~') && !PartialExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }
        }
    }

    private static bool IsOlderThan(InboxEntry entry, TimeSpan age) => DateTime.UtcNow - entry.SinceUtc >= age;

    private static bool IsUnchanged(string path, InboxEntry entry)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == entry.Size && info.LastWriteTimeUtc == entry.ModifiedUtc;
    }

    private static bool IsReleased(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ClearStaging(string staging)
    {
        if (!Directory.Exists(staging))
            return;
        foreach (var leftover in Directory.EnumerateFiles(staging, "*" + VerifiedMove.PartialExtension))
        {
            try { File.Delete(leftover); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static RunLock LockForUndo(string stateDirectory) => RunLock.Acquire(stateDirectory, LockName);
}
