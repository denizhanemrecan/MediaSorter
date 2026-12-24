using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static partial class DuplicateFinder
{
    private const int EdgeBytes = 64 * 1024;

    private sealed record Photo(DuplicateFile File, ImageFingerprint Fingerprint, DateTime? TakenAt);

    public static async Task<DuplicateReport> FindAsync(DuplicateOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        progress?.Report(new ProgressInfo("Scanning", 0, 0));
        var skips = new SkipLog();
        var files = await Task.Run(() => Enumerate(options, skips, ct), ct).ConfigureAwait(false);

        var exact = await FindExactAsync(files, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        if (!options.FindSimilar)
            return new DuplicateReport(exact, [], files.Count, "turned off") { Skipped = skips.ToList() };
        if (FfmpegTools.Locate(options.FfmpegDirectory) is not { } ffmpeg)
            return new DuplicateReport(exact, [], files.Count, "ffmpeg not found") { Skipped = skips.ToList() };

        var extras = exact.SelectMany(g => g.Extras).Select(f => f.Path).ToHashSet(PathRules.Comparer);
        var distinct = files.Where(f => !extras.Contains(f.Path)).ToList();
        var media = await SelectAsync(distinct, f => Classify(f, skips), "Sorting by format", SkipStep.CompareLooks, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var photos = await SelectAsync(media.Where(m => !m.IsMoving).Select(m => m.File).ToList(), (f, token) => ReadPhotoAsync(f, ffmpeg, token), "Reading photos", SkipStep.CompareLooks, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var clips = await SelectAsync(media.Where(m => m.IsMoving).Select(m => m.File).ToList(), (f, token) => ReadClipAsync(f, ffmpeg, token), "Reading videos", SkipStep.CompareLooks, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var samePixels = await FindSamePixelsAsync(photos, ffmpeg, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var samePixelExtras = samePixels.SelectMany(g => g.Extras).Select(f => f.Path).ToHashSet(PathRules.Comparer);
        var similar = await JudgeAsync(FindSimilar(photos.Where(p => !samePixelExtras.Contains(p.File.Path)), progress, ct), ffmpeg, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var videos = await CompareClipsAsync(clips, ffmpeg, skips, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        return new DuplicateReport(exact, [.. similar, .. videos.Similar], files.Count)
        {
            SamePixels = [.. samePixels, .. videos.Same],
            Skipped = skips.ToList()
        };
    }

    private sealed record TypedFile(DuplicateFile File, bool IsMoving);

    private static TypedFile? Classify(DuplicateFile file, SkipLog skips) =>
        WithType(file, skips) is { } typed ? new TypedFile(typed, typed.Type.Kind == MediaKind.Video || Animation.IsAnimated(typed.Path, typed.Type)) : null;

    private static List<DuplicateFile> Enumerate(DuplicateOptions options, SkipLog skips, CancellationToken ct)
    {
        var target = Path.GetFullPath(options.TargetRoot);
        var excluded = new[] { Planner.StateFolder, Planner.DuplicatesFolder, Planner.PeopleFolder }.Select(f => Path.Combine(target, f) + Path.DirectorySeparatorChar).ToArray();
        var seen = new HashSet<string>(PathRules.Comparer);
        var result = new List<DuplicateFile>();
        var unreachable = new List<SkippedFile>();
        foreach (var source in options.Sources.Select(Path.GetFullPath))
        {
            var root = File.Exists(source) ? Path.GetDirectoryName(source)! : source;
            foreach (var path in Planner.EnumerateSources([source], excluded, ct, unreachable))
            {
                if (!seen.Add(path))
                    continue;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length > 0)
                        result.Add(new DuplicateFile(path, root, info.Length, info.LastWriteTimeUtc, FileType.Unknown));
                    else if (MediaNames.LooksLikeMedia(path))
                        skips.Add(new SkippedFile(path, FileType.Unknown, SkipStep.Compare, SkipReason.Empty));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skips.Add(SkippedFile.From(path, SkipStep.Compare, ex));
                }
            }
        }
        unreachable.ForEach(skips.Add);
        return result;
    }

    private static async Task<List<DuplicateGroup>> FindExactAsync(List<DuplicateFile> files, SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var sameSize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        var media = await SelectAsync(sameSize, f => WithType(f, skips), "Comparing sizes", SkipStep.Compare, skips, parallelism, progress, ct).ConfigureAwait(false);
        var sameEdges = await RegroupAsync(media.GroupBy(f => f.Size.ToString()), f => Hash(f, EdgeBytes), "Comparing file ends", skips, parallelism, progress, ct).ConfigureAwait(false);
        var identical = await RegroupAsync(sameEdges, f => Hash(f, long.MaxValue), "Comparing contents", skips, parallelism, progress, ct).ConfigureAwait(false);
        return identical
            .Select(g => g.OrderBy(f => CopyNamePattern().IsMatch(Path.GetFileNameWithoutExtension(f.Path)))
                .ThenBy(f => f.ModifiedUtc)
                .ThenBy(f => f.Path.Length)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList())
            .Select(g => new DuplicateGroup(DuplicateKind.Exact, g[0], g.Skip(1).ToList()))
            .OrderByDescending(g => g.ExtraBytes)
            .ToList();
    }

    private static async Task<List<IGrouping<string, DuplicateFile>>> RegroupAsync(IEnumerable<IGrouping<string, DuplicateFile>> groups,
        Func<DuplicateFile, string> key, string stage, SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var candidates = groups.Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        var keyed = await SelectAsync(candidates, f => Tuple.Create(f, key(f)), stage, SkipStep.Compare, skips, parallelism, progress, ct).ConfigureAwait(false);
        return keyed.GroupBy(t => $"{t.Item1.Size}:{t.Item2}", t => t.Item1).Where(g => g.Count() > 1).ToList();
    }

    private static async Task<List<DuplicateGroup>> FindSamePixelsAsync(List<Photo> photos, FfmpegTools ffmpeg, SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var candidates = photos.Where(p => !p.File.IsDamaged)
            .GroupBy(p => (p.File.Width, p.File.Height))
            .SelectMany(sameSize => WithLookAlike(sameSize.ToArray(), ct))
            .Select(p => p.File)
            .ToList();
        var hashed = await SelectAsync(candidates, async (f, token) =>
                await HashPictureAsync(f, ffmpeg, token).ConfigureAwait(false) is { } hash ? Tuple.Create(f, hash) : null,
            "Comparing pixels", SkipStep.CompareLooks, skips, Math.Max(1, parallelism / 2), progress, ct).ConfigureAwait(false);
        return hashed
            .GroupBy(t => (t.Item1.Width, t.Item1.Height, t.Item2), t => t.Item1)
            .Where(g => g.Count() > 1)
            .Select(g => ToSameContentGroup(g.Select(WithMakeup)))
            .OrderByDescending(g => g.ExtraBytes)
            .ToList();
    }

    private static DuplicateGroup ToSameContentGroup(IEnumerable<DuplicateFile> files)
    {
        var sorted = files.OrderByDescending(f => f.HasCaptureDate)
            .ThenByDescending(f => f.HasLocation)
            .ThenByDescending(f => f.Origin == PhotoOrigin.Camera)
            .ThenBy(f => CopyNamePattern().IsMatch(Path.GetFileNameWithoutExtension(f.Path)))
            .ThenByDescending(f => f.Size)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new DuplicateGroup(DuplicateKind.SamePixels, sorted[0], sorted.Skip(1).ToList());
    }

    private static IEnumerable<Photo> WithLookAlike(Photo[] photos, CancellationToken ct)
    {
        var hasLookAlike = new bool[photos.Length];
        Parallel.For(0, photos.Length, new ParallelOptions { CancellationToken = ct }, i =>
        {
            for (int j = i + 1; j < photos.Length; j++)
            {
                if (photos[i].Fingerprint.Match(photos[j].Fingerprint) is null)
                    continue;
                Volatile.Write(ref hasLookAlike[i], true);
                Volatile.Write(ref hasLookAlike[j], true);
            }
        });
        return photos.Where((_, i) => hasLookAlike[i]);
    }

    private static async Task<string?> HashPictureAsync(DuplicateFile file, FfmpegTools ffmpeg, CancellationToken ct)
    {
        try
        {
            if (RawPhoto.IsRaw(file.Type))
                return RawPhoto.HashSensorData(file.Path);
            if (file.Type.Format == "TIFF" && File.ReadAllBytes(file.Path) is var data && TiffLayout.ReadPages(data) is { Pages.Count: > 1 } tiff)
                return tiff.HashPictures(data);
            return await ffmpeg.HashPixelsAsync(file.Path, file.Type.Format, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static List<List<Photo>> FindSimilar(IEnumerable<Photo> distinct, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var photos = distinct
            .OrderBy(p => p.File.IsDamaged)
            .ThenBy(p => p.File.Origin == PhotoOrigin.Upscaled)
            .ThenByDescending(p => (long)p.File.Width * p.File.Height)
            .ThenBy(p => p.TakenAt is null)
            .ThenByDescending(p => p.File.Size)
            .ThenBy(p => p.File.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var groups = new List<List<Photo>>();
        var taken = new bool[photos.Count];
        var similarity = new double?[photos.Count];
        for (int i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 200 == 0)
                progress?.Report(new ProgressInfo("Comparing photos", i, photos.Count));
            if (taken[i])
                continue;
            var keep = photos[i];
            Parallel.For(i + 1, photos.Count, j =>
                similarity[j] = taken[j] || AreSeparateShots(keep, photos[j]) ? null : keep.Fingerprint.Match(photos[j].Fingerprint));

            var group = new List<Photo> { keep };
            for (int j = i + 1; j < photos.Count; j++)
            {
                if (similarity[j] is not { } s)
                    continue;
                taken[j] = true;
                group.Add(photos[j] with { File = photos[j].File with { Similarity = s } });
            }
            if (group.Count > 1)
                groups.Add(group);
        }
        return groups;
    }

    private static async Task<List<DuplicateGroup>> JudgeAsync(List<List<Photo>> groups, FfmpegTools ffmpeg, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var judged = new DuplicateGroup[groups.Count];
        int done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, groups.Count), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism / 2), CancellationToken = ct }, async (i, token) =>
        {
            var photos = (await WithSavedFromAsync(groups[i], ffmpeg, token).ConfigureAwait(false)).ToDictionary(p => p.File.Path);
            judged[i] = ToSimilarGroup(groups[i].Select(p => photos[p.File.Path].File).ToList(), (a, b) =>
                AreSeparateShots(photos[a.Path], photos[b.Path]) ? null : photos[a.Path].Fingerprint.Match(photos[b.Path].Fingerprint));
            progress?.Report(new ProgressInfo("Comparing compression", Interlocked.Increment(ref done), groups.Count));
        }).ConfigureAwait(false);
        return judged.Where(g => g.Extras.Count > 0).ToList();
    }

    private static async Task<List<Photo>> WithSavedFromAsync(List<Photo> group, FfmpegTools ffmpeg, CancellationToken ct)
    {
        var photos = group.Select(p => p with { File = WithMakeup(p.File) }).ToList();
        var result = new List<Photo>();
        foreach (var photo in photos)
        {
            var sources = new List<string>();
            foreach (var other in photos)
                if (photo.File is { IsDamaged: false, Makeup.Jpeg: { } jpeg } && other.File.Makeup?.Jpeg is { } coarser
                    && await ResaveDetector.WasSavedFromAsync(photo.File.Path, jpeg, coarser, ffmpeg, ct).ConfigureAwait(false))
                    sources.Add(other.File.Path);
            result.Add(photo with { File = photo.File with { SavedFrom = sources } });
        }
        return result;
    }

    private static DuplicateFile WithMakeup(DuplicateFile file) => file with { Makeup = PhotoMakeup.Read(file.Path, file.Type) };

    private static DuplicateGroup ToSimilarGroup(IReadOnlyList<DuplicateFile> files, Func<DuplicateFile, DuplicateFile, double?> similarity)
    {
        var best = files[0];
        var verdict = OriginalVerdict.Judge(files);
        if (verdict.Original is { } original && files.Any(f => !f.IsDamaged && original.HoldsLessThan(f)))
            verdict = new OriginalVerdict(null, "the likely original is shorter or has fewer pages than another one");
        if (files.Any(f => !f.IsDamaged && (verdict.Original ?? best).HoldsLessThan(f)))
        {
            var fullest = files.First(f => !f.IsDamaged && !files.Any(o => !o.IsDamaged && f.HoldsLessThan(o)));
            var matching = files.Where(f => f.Path != fullest.Path && similarity(fullest, f) is not null).Select(f => f with { Similarity = similarity(fullest, f)!.Value }).ToList();
            return new DuplicateGroup(DuplicateKind.Similar, fullest with { Similarity = 1 }, matching) { Verdict = verdict };
        }
        var better = verdict.Original ?? FindSourceOf(best, files);
        if (better is not null && better.Path != best.Path)
        {
            var others = files.Where(f => f.Path != better.Path).Select(f => (File: f, Similarity: similarity(better, f))).ToList();
            if (others.All(o => o.Similarity is not null))
                return new DuplicateGroup(DuplicateKind.Similar, better with { Similarity = 1 }, others.Select(o => o.File with { Similarity = o.Similarity!.Value }).ToList()) { Verdict = verdict };
            if (verdict.IsStrong)
                verdict = new OriginalVerdict(null, "not all of these look like the one with complete camera data");
        }
        return new DuplicateGroup(DuplicateKind.Similar, best, files.Skip(1).ToList()) { Verdict = verdict };
    }

    private static DuplicateFile? FindSourceOf(DuplicateFile best, IReadOnlyList<DuplicateFile> files) =>
        best.Origin == PhotoOrigin.Camera
            ? null
            : files.FirstOrDefault(f => best.WasSavedFrom(f) && f is { SavedFrom.Count: 0, IsDamaged: false }
                                        && (f.HasCaptureDate || !best.HasCaptureDate) && (f.HasLocation || !best.HasLocation));

    private static bool AreSeparateShots(Photo a, Photo b) => a.TakenAt is { } x && b.TakenAt is { } y && x != y;

    private static async Task<GrayImage?> DecodeAsync(DuplicateFile photo, FfmpegTools ffmpeg, CancellationToken ct)
    {
        if (!RawPhoto.IsRaw(photo.Type))
            return await ffmpeg.DecodeGrayAsync(photo.Path, photo.Type.Format, ImageFingerprint.Side, ct).ConfigureAwait(false);
        if (RawPhoto.Read(photo.Path) is not { } raw || await ffmpeg.DecodeJpegGrayAsync(raw.Preview, ImageFingerprint.Side, ct).ConfigureAwait(false) is not { } preview)
            return null;
        var (width, height) = raw.Orientation >= 5 ? (preview.Height, preview.Width) : (preview.Width, preview.Height);
        return new GrayImage(RawPhoto.Turn(preview.Pixels, ImageFingerprint.Side, raw.Orientation), width, height, preview.HasErrors);
    }

    private static async Task<Photo?> ReadPhotoAsync(DuplicateFile photo, FfmpegTools ffmpeg, CancellationToken ct)
    {
        if (await DecodeAsync(photo, ffmpeg, ct).ConfigureAwait(false) is not { } image)
            throw new SkipException(SkipReason.PictureUnreadable);
        if (ImageFingerprint.Create(image.Pixels, image.Width, image.Height) is not { } fingerprint)
            throw new SkipException(SkipReason.NearlyBlank);

        var structure = await HealthChecker.CheckAsync(photo.Path, photo.Type, VerifyOptions.StructureOnly, ct).ConfigureAwait(false);
        bool hasShutterTime = DateResolver.TryFromMetadata(photo.Path, out var date, out var detail) && detail.EndsWith("Date/Time Original", StringComparison.Ordinal);
        var traces = PhotoTraces.Read(photo.Path, photo.Type);
        return new Photo(photo with { Width = image.Width, Height = image.Height, IsDamaged = image.HasErrors || structure.IsBroken, HasCaptureDate = hasShutterTime, HasLocation = traces.HasLocation, Origin = traces.Origin },
            fingerprint, hasShutterTime ? date : null);
    }

    private static DuplicateFile? WithType(DuplicateFile file, SkipLog skips)
    {
        var type = FileTypeDetector.Detect(file.Path);
        if (type.Kind != MediaKind.Unknown)
            return file with { Type = type };
        if (MediaNames.LooksLikeMedia(file.Path))
            skips.Add(new SkippedFile(file.Path, type, SkipStep.Compare, SkipReason.UnknownFormat));
        return null;
    }

    private static string Hash(DuplicateFile file, long edgeBytes)
    {
        using var fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        if (fs.Length / 2 <= edgeBytes)
            return Convert.ToHexString(SHA256.HashData(fs));
        var edges = new byte[2 * edgeBytes];
        fs.ReadExactly(edges, 0, (int)edgeBytes);
        fs.Seek(-edgeBytes, SeekOrigin.End);
        fs.ReadExactly(edges, (int)edgeBytes, (int)edgeBytes);
        return Convert.ToHexString(SHA256.HashData(edges));
    }

    private static Task<List<TOut>> SelectAsync<TOut>(List<DuplicateFile> files, Func<DuplicateFile, TOut?> select, string stage, SkipStep step,
        SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct) where TOut : class =>
        SelectAsync(files, (f, _) => Task.FromResult(select(f)), stage, step, skips, parallelism, progress, ct);

    private static Task<List<TOut>> SelectAsync<TOut>(List<DuplicateFile> files, Func<DuplicateFile, CancellationToken, Task<TOut?>> select, string stage, SkipStep step,
        SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct) where TOut : class =>
        SelectAsync(files, select, f => f.Path, stage, step, skips, parallelism, progress, ct);

    private static async Task<List<TOut>> SelectAsync<TIn, TOut>(List<TIn> items, Func<TIn, CancellationToken, Task<TOut?>> select, Func<TIn, string> path, string stage, SkipStep step,
        SkipLog skips, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct) where TOut : class
    {
        var results = new ConcurrentBag<TOut>();
        int done = 0;
        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, async (item, token) =>
        {
            try
            {
                if (await select(item, token).ConfigureAwait(false) is { } result)
                    results.Add(result);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skips.Add(SkippedFile.From(path(item), step, ex));
            }
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == items.Count)
                progress?.Report(new ProgressInfo(stage, n, items.Count, path(item)));
        }).ConfigureAwait(false);
        return results.ToList();
    }

    [GeneratedRegex(@"(\(\d+\)|[-_ ](copy|kopya)( ?\(\d+\))?|_\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyNamePattern();
}
