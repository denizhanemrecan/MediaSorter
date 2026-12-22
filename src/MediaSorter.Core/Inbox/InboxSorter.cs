using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

public sealed record InboxResult(int Sorted = 0, int Duplicates = 0, int Broken = 0, int Waiting = 0, int Damaged = 0, int LeftAlone = 0,
    IReadOnlyList<SkippedFile>? Skipped = null, string? Problem = null, int SetAside = 0)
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
        var skipped = new List<SkippedFile>();
        var entries = Observe(job.Inbox, before, skipped, ct);
        if (waitForSettle && entries.Values.Any(e => e.Hold == InboxHold.Arriving && !IsOlderThan(e, settle)))
        {
            await Task.Delay(settle, ct).ConfigureAwait(false);
            skipped.Clear();
            entries = Observe(job.Inbox, entries, skipped, ct);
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
            Skipped = [.. outcome.Skipped ?? [], .. skipped, .. entries.Where(e => e.Value.Hold == InboxHold.NotMedia).Select(e => Unrecognised(e.Key)).OfType<SkippedFile>()],
            Waiting = entries.Values.Count(e => e.Hold == InboxHold.Arriving),
            Damaged = entries.Values.Count(e => e.Hold == InboxHold.Damaged),
            LeftAlone = entries.Values.Count(e => e.Hold is InboxHold.NotMedia or InboxHold.Undone)
        };
    }

    public static int CountFiles(string inbox, CancellationToken ct) => Enumerate(inbox, null, ct).Count();

    private static SkippedFile? Unrecognised(string path) => MediaNames.LooksLikeMedia(path)
        ? new SkippedFile(path, FileType.Unknown, SkipStep.Check, SkipReason.UnknownFormat)
        : null;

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
        var skipped = new List<SkippedFile>();
        foreach (var item in plan.Items)
        {
            var path = item.SourcePath;
            if (!entries.TryGetValue(path, out var entry))
                continue;
            switch (item.Action)
            {
                case PlanAction.SkipError:
                    skipped.Add(item.Skip!);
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
            moves.Add(new PendingMove(path, destination, SkipStep.Move, () => IsUnchanged(path, entry) && IsReleased(path) ? null : SkipReason.Changed));
        }
        if (moves.Count == 0)
            return new InboxResult(Skipped: skipped);

        var result = await Executor.MoveJournaledAsync(moves, target, Executor.InboxJournal, "Moving", progress, ct, staging).ConfigureAwait(false);
        skipped.AddRange(result.Skipped);

        var moved = kinds.Where(k => !File.Exists(k.Key)).Select(k => k.Value).ToList();
        foreach (var item in moved)
            entries.Remove(item.SourcePath);
        int duplicates = moved.Count(i => i.Action == PlanAction.SkipDuplicate);
        int sorted = moved.Count(i => i.IsActionable && i.Category == PlanCategory.Gallery);
        int setAside = moved.Count(i => i.Category == PlanCategory.SetAside && i.IsActionable);
        return new InboxResult(sorted, duplicates, moved.Count - sorted - duplicates - setAside, Skipped: skipped, SetAside: setAside);
    }

    private static Dictionary<string, InboxEntry> Observe(string inbox, Dictionary<string, InboxEntry> known, ICollection<SkippedFile> skipped, CancellationToken ct)
    {
        var entries = new Dictionary<string, InboxEntry>(PathRules.Comparer);
        foreach (var file in Enumerate(inbox, skipped, ct))
            entries[file.FullName] = known.TryGetValue(file.FullName, out var old) && old.Size == file.Length && old.ModifiedUtc == file.LastWriteTimeUtc
                ? old
                : new InboxEntry(file.Length, file.LastWriteTimeUtc, DateTime.UtcNow, InboxHold.Arriving);
        return entries;
    }

    private static IEnumerable<FileInfo> Enumerate(string inbox, ICollection<SkippedFile>? skipped, CancellationToken ct) =>
        FolderReader.ReadTree([new DirectoryInfo(Path.GetFullPath(inbox))], skipped, IsWanted, ct).Where(f => !IsOnlineOnly(f, skipped));

    private static bool IsOnlineOnly(FileInfo file, ICollection<SkippedFile>? skipped)
    {
        if ((file.Attributes & OnlineOnly) == 0)
            return false;
        if (MediaNames.LooksLikeMedia(file.FullName))
            skipped?.Add(new SkippedFile(file.FullName, FileType.Unknown, SkipStep.Check, SkipReason.OnlineOnly));
        return true;
    }

    private static bool IsWanted(FileSystemInfo entry) =>
        !entry.Name.StartsWith('.') && (entry.Attributes & FileAttributes.Hidden) == 0
        && (entry is not FileInfo || !entry.Name.StartsWith('~') && !PartialExtensions.Contains(entry.Extension, StringComparer.OrdinalIgnoreCase));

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
