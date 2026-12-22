using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Skips;

public static class FolderReader
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes OnlineOnly = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    public static IReadOnlyList<FileSystemInfo> Read(DirectoryInfo folder, FileAttributes ignored, ICollection<SkippedFile>? skipped)
    {
        var entries = new List<FileSystemInfo>();
        try
        {
            foreach (var entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = ignored }))
                entries.Add(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            skipped?.Add(SkippedFile.Folder(folder.FullName, SkipReasons.Of(ex)));
        }
        return entries;
    }

    public static IEnumerable<FileInfo> ReadTree(IEnumerable<DirectoryInfo> roots, ICollection<SkippedFile>? skipped, Func<FileSystemInfo, bool> isWanted, CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>(roots);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Read(folder, FileAttributes.System, skipped))
            {
                ct.ThrowIfCancellationRequested();
                if (!isWanted(entry) || IsLeftOut(entry, skipped))
                    continue;
                if (entry is DirectoryInfo sub)
                    pending.Push(sub);
                else if (entry is FileInfo file)
                    yield return file;
            }
        }
    }

    private static bool IsLink(FileSystemInfo entry)
    {
        try
        {
            return entry.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsLeftOut(FileSystemInfo entry, ICollection<SkippedFile>? skipped)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
            return false;
        SkipReason? reason = IsLink(entry) ? SkipReason.Link
            : entry is FileInfo && (entry.Attributes & OnlineOnly) != 0 ? SkipReason.OnlineOnly
            : null;
        if (reason is not { } why)
            return false;
        if (entry is DirectoryInfo)
            skipped?.Add(SkippedFile.Folder(entry.FullName, why));
        else if (MediaNames.LooksLikeMedia(entry.FullName))
            skipped?.Add(new SkippedFile(entry.FullName, FileType.Unknown, SkipStep.Check, why));
        return true;
    }
}
