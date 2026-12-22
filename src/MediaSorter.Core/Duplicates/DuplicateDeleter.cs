using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public sealed record DeletionResult(int Deleted, long FreedBytes, IReadOnlyList<SkippedFile> Skipped);

public static class DuplicateDeleter
{
    private const int BufferSize = 1 << 20;

    public static async Task<DeletionResult> DeleteAsync(IReadOnlyList<DuplicateMove> extras, DuplicateKind kind, string targetRoot, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        DuplicateMover.RequireSeparateKeepers(extras);
        using var runLock = RunLock.Acquire(Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder), Executor.TargetLock);

        int deleted = 0;
        long freed = 0;
        var skipped = new List<SkippedFile>();
        for (int i = 0; i < extras.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (file, kept) = extras[i];
            progress?.Report(new ProgressInfo("Deleting", i, extras.Count, file.Path));
            try
            {
                await DeleteWhileKeptIsIntactAsync(file, kept, mustBeIdentical: kind == DuplicateKind.Exact, ct).ConfigureAwait(false);
                deleted++;
                freed += file.Size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(file.Path, SkipStep.Delete, ex, file.Type));
            }
        }
        progress?.Report(new ProgressInfo("Done", extras.Count, extras.Count));
        return new DeletionResult(deleted, freed, skipped);
    }

    private static async Task DeleteWhileKeptIsIntactAsync(DuplicateFile file, DuplicateFile kept, bool mustBeIdentical, CancellationToken ct)
    {
        if (!file.IsUnchanged() || !kept.IsUnchanged())
            throw new SkipException(SkipReason.Changed);

        var doomed = $"{file.Path}.{Guid.NewGuid():N}.deleting";
        File.Move(file.Path, doomed);
        bool deleted = false;
        try
        {
            await using (var keptStream = OpenRead(kept.Path))
            {
                if (keptStream.Length != kept.Size)
                    throw new SkipException(SkipReason.Changed);
                if (!mustBeIdentical)
                    await keptStream.CopyToAsync(Stream.Null, BufferSize, ct).ConfigureAwait(false);
                else if (!await HasSameContentAsync(keptStream, doomed, ct).ConfigureAwait(false))
                    throw new SkipException(SkipReason.NotIdentical);
                File.Delete(doomed);
            }
            deleted = true;
        }
        finally
        {
            if (!deleted)
                File.Move(doomed, file.Path);
        }
    }

    private static async Task<bool> HasSameContentAsync(FileStream kept, string doomed, CancellationToken ct)
    {
        await using var other = OpenRead(doomed);
        if (other.Length != kept.Length)
            return false;
        var a = new byte[BufferSize];
        var b = new byte[BufferSize];
        while (true)
        {
            int read = await kept.ReadAtLeastAsync(a, a.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            int otherRead = await other.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            if (!a.AsSpan(0, read).SequenceEqual(b.AsSpan(0, otherRead)))
                return false;
            if (read < a.Length)
                return true;
        }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
}
