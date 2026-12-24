using System.Collections.Concurrent;
using System.Numerics.Tensors;
using System.Security.Cryptography;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

public sealed record PeopleScanResult(int Looked, int Unchanged, int WithFaces, IReadOnlyList<SkippedFile> Skipped);

public static class PeopleScan
{
    private const int MostAtOnce = 4;
    private const int FilesBetweenSaves = 250;
    private const int SamplePart = 64 * 1024;
    private const float SameInOneVideo = 0.5f;

    public static async Task<PeopleScanResult> RunAsync(PeopleLibrary library, IReadOnlyList<string> sources, FfmpegTools? ffmpeg, IFaceReader faces,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        using var _ = library.Lock();
        using var gentle = LowPriority.Borrow();
        progress?.Report(new ProgressInfo("Finding photos and videos", 0, 0));
        var skipped = new List<SkippedFile>();
        var found = MediaFiles.Find(sources, SkipStep.Faces, skipped, ct).DistinctBy(f => f.Path, PathRules.Comparer).ToList();
        if (ffmpeg is null)
            return new PeopleScanResult(0, 0, 0, [.. skipped, .. found.Select(f => new SkippedFile(f.Path, f.Type, SkipStep.Faces, SkipReason.NeedsFfmpeg))]);

        var pending = found.Where(f => !IsUnchanged(library.At(f.Path), f.Path)).ToList();

        var byContent = library.Files.GroupBy(f => f.Content).ToDictionary(g => g.Key, g => g.First());
        var seenByContent = new ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<KnownFace>>>>();
        var gate = new object();
        int done = 0, looked = 0, withFaces = 0;
        try
        {
            await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, MostAtOnce), CancellationToken = ct }, async (file, token) =>
            {
                try
                {
                    await LookAtAsync(file, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lock (gate)
                        skipped.Add(SkippedFile.From(file.Path, SkipStep.Faces, ex, file.Type));
                }
                lock (gate)
                {
                    progress?.Report(new ProgressInfo("Looking for faces", ++done, pending.Count, file.Path));
                    if (done % FilesBetweenSaves == 0)
                        library.SaveLocked();
                }
            }).ConfigureAwait(false);
            ForgetGone(library, sources);
            progress?.Report(new ProgressInfo("Grouping faces", 0, 0));
        }
        finally
        {
            library.Group(CancellationToken.None);
            library.SaveLocked();
        }
        return new PeopleScanResult(looked, found.Count - pending.Count, withFaces, skipped);

        async Task LookAtAsync(MediaFile file, CancellationToken token)
        {
            var info = new FileInfo(file.Path);
            if (info.Length == 0)
                throw new SkipException(SkipReason.Empty);
            var content = await SummariseAsync(file.Path, token).ConfigureAwait(false);
            long modified = info.LastWriteTimeUtc.Ticks;
            lock (gate)
            {
                if (library.At(file.Path) is { } former && former.Content != content)
                {
                    library.Remove(former.Path);
                    byContent.Remove(former.Content);
                }
                if (byContent.TryGetValue(content, out var known))
                {
                    if (!File.Exists(known.Path) || PathRules.Comparer.Equals(known.Path, file.Path))
                        library.MoveTo(known, file.Path, modified);
                    return;
                }
            }
            var seen = await seenByContent.GetOrAdd(content, _ => new(() => SeeAsync(file, ffmpeg, faces, token))).Value.ConfigureAwait(false);
            lock (gate)
            {
                var entry = new KnownFile { Path = file.Path, Size = info.Length, ModifiedTicks = modified, Type = file.Type, Content = content, Faces = seen };
                if (!byContent.TryAdd(content, entry))
                    return;
                library.Put(entry);
                looked++;
                if (seen.Count > 0)
                    withFaces++;
            }
        }
    }

    private static async Task<IReadOnlyList<KnownFace>> SeeAsync(MediaFile file, FfmpegTools ffmpeg, IFaceReader faces, CancellationToken ct)
    {
        var seen = new ConcurrentBag<KnownFace>();
        bool readable = false;
        await foreach (var (picture, moment) in ffmpeg.SamplePicturesAsync(file.Path, file.Type, FaceReader.PictureSide, ct).ConfigureAwait(false))
        {
            readable = true;
            foreach (var face in faces.Read(picture))
                seen.Add(new KnownFace { Area = face.Area, Signature = face.Signature, Moment = moment });
        }
        return readable ? BestOfEach(seen) : throw new SkipException(SkipReason.PictureUnreadable);
    }

    private static List<KnownFace> BestOfEach(IEnumerable<KnownFace> faces)
    {
        var best = new List<KnownFace>();
        foreach (var face in faces.OrderByDescending(f => f.Area.Size))
            if (!best.Exists(b => b.Moment != face.Moment && TensorPrimitives.Dot(b.Direction, face.Direction) >= SameInOneVideo))
                best.Add(face);
        return best;
    }

    private static bool IsUnchanged(KnownFile? known, string path) =>
        known is not null && new FileInfo(path) is { Exists: true } info && info.Length == known.Size && info.LastWriteTimeUtc.Ticks == known.ModifiedTicks;

    private static void ForgetGone(PeopleLibrary library, IReadOnlyList<string> sources)
    {
        var folders = sources.Where(Directory.Exists).Select(s => Path.TrimEndingDirectorySeparator(Path.GetFullPath(s)) + Path.DirectorySeparatorChar).ToList();
        foreach (var path in library.Files.Select(f => f.Path).Where(p => folders.Exists(f => p.StartsWith(f, PathRules.Comparison)) && !File.Exists(p)).ToList())
            library.Remove(path);
    }

    private static async Task<string> SummariseAsync(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(file.Length));
        var part = new byte[SamplePart];
        foreach (var start in new[] { 0, file.Length / 2, Math.Max(0, file.Length - SamplePart) })
        {
            file.Position = start;
            int read = await file.ReadAtLeastAsync(part, part.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            hash.AppendData(part, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
