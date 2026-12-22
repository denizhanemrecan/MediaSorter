using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static partial class DuplicateFinder
{
    private const int EdgeBytes = 64 * 1024;

    private sealed record Photo(DuplicateFile File, ImageFingerprint Fingerprint, DateTime? TakenAt);

    public static async Task<DuplicateReport> FindAsync(DuplicateOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        progress?.Report(new ProgressInfo("Scanning", 0, 0));
        var files = await Task.Run(() => Enumerate(options, ct), ct).ConfigureAwait(false);

        var exact = await FindExactAsync(files, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        if (!options.FindSimilar)
            return new DuplicateReport(exact, [], files.Count, "turned off");
        if (FfmpegTools.Locate(options.FfmpegDirectory) is not { } ffmpeg)
            return new DuplicateReport(exact, [], files.Count, "ffmpeg not found");

        var extras = exact.SelectMany(g => g.Extras).Select(f => f.Path).ToHashSet(PathRules.Comparer);
        var distinct = files.Where(f => !extras.Contains(f.Path)).ToList();
        var photos = await SelectAsync(distinct, (f, token) => ReadPhotoAsync(f, ffmpeg, token), "Reading photos", options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var samePixels = await FindSamePixelsAsync(photos, ffmpeg, options.MaxParallelism, progress, ct).ConfigureAwait(false);
        var samePixelExtras = samePixels.SelectMany(g => g.Extras).Select(f => f.Path).ToHashSet(PathRules.Comparer);
        var similar = FindSimilar(photos.Where(p => !samePixelExtras.Contains(p.File.Path)), progress, ct);
        return new DuplicateReport(exact, similar, files.Count) { SamePixels = samePixels };
    }

    private static List<DuplicateFile> Enumerate(DuplicateOptions options, CancellationToken ct)
    {
        var target = Path.GetFullPath(options.TargetRoot);
        var excluded = new[] { Planner.StateFolder, Planner.DuplicatesFolder }.Select(f => Path.Combine(target, f) + Path.DirectorySeparatorChar).ToArray();
        var seen = new HashSet<string>(PathRules.Comparer);
        var result = new List<DuplicateFile>();
        foreach (var source in options.Sources.Select(Path.GetFullPath))
        {
            var root = File.Exists(source) ? Path.GetDirectoryName(source)! : source;
            foreach (var path in Planner.EnumerateSources([source], excluded, ct))
            {
                if (!seen.Add(path))
                    continue;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length > 0)
                        result.Add(new DuplicateFile(path, root, info.Length, info.LastWriteTimeUtc, FileType.Unknown));
                }
                catch (IOException) { }
            }
        }
        return result;
    }

    private static async Task<List<DuplicateGroup>> FindExactAsync(List<DuplicateFile> files, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var sameSize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        var media = await SelectAsync(sameSize, WithType, "Comparing sizes", parallelism, progress, ct).ConfigureAwait(false);
        var sameEdges = await RegroupAsync(media.GroupBy(f => f.Size.ToString()), f => Hash(f, EdgeBytes), "Comparing file ends", parallelism, progress, ct).ConfigureAwait(false);
        var identical = await RegroupAsync(sameEdges, f => Hash(f, long.MaxValue), "Comparing contents", parallelism, progress, ct).ConfigureAwait(false);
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
        Func<DuplicateFile, string?> key, string stage, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var candidates = groups.Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        var keyed = await SelectAsync(candidates, f => key(f) is { } k ? Tuple.Create(f, k) : null, stage, parallelism, progress, ct).ConfigureAwait(false);
        return keyed.GroupBy(t => $"{t.Item1.Size}:{t.Item2}", t => t.Item1).Where(g => g.Count() > 1).ToList();
    }

    private static async Task<List<DuplicateGroup>> FindSamePixelsAsync(List<Photo> photos, FfmpegTools ffmpeg, int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var candidates = photos.Where(p => !p.File.IsDamaged)
            .GroupBy(p => (p.File.Width, p.File.Height))
            .SelectMany(sameSize => WithLookAlike(sameSize.ToArray(), ct))
            .Select(p => p.File)
            .ToList();
        var hashed = await SelectAsync(candidates, async (f, token) =>
                HasSingleFrame(f) && await ffmpeg.HashPixelsAsync(f.Path, f.Type.Format, token).ConfigureAwait(false) is { } hash ? Tuple.Create(f, hash) : null,
            "Comparing pixels", Math.Max(1, parallelism / 2), progress, ct).ConfigureAwait(false);
        return hashed
            .GroupBy(t => (t.Item1.Width, t.Item1.Height, t.Item2), t => t.Item1)
            .Where(g => g.Count() > 1)
            .Select(g => g.OrderByDescending(f => f.HasCaptureDate)
                .ThenByDescending(f => f.HasLocation)
                .ThenByDescending(f => f.Origin == PhotoOrigin.Camera)
                .ThenBy(f => CopyNamePattern().IsMatch(Path.GetFileNameWithoutExtension(f.Path)))
                .ThenByDescending(f => f.Size)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList())
            .Select(g => new DuplicateGroup(DuplicateKind.SamePixels, g[0], g.Skip(1).ToList()))
            .OrderByDescending(g => g.ExtraBytes)
            .ToList();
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

    private static bool HasSingleFrame(DuplicateFile file)
    {
        try
        {
            return file.Type.Format switch
            {
                "JPEG" or "BMP" or "HEIC" => true,
                "PNG" => File.ReadAllBytes(file.Path).AsSpan().IndexOf("acTL"u8) < 0,
                "WEBP" => File.ReadAllBytes(file.Path).AsSpan().IndexOf("ANIM"u8) < 0,
                _ => false
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<DuplicateGroup> FindSimilar(IEnumerable<Photo> distinct, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var photos = distinct
            .OrderBy(p => p.File.IsDamaged)
            .ThenBy(p => p.File.Origin == PhotoOrigin.Upscaled)
            .ThenByDescending(p => (long)p.File.Width * p.File.Height)
            .ThenBy(p => p.TakenAt is null)
            .ThenByDescending(p => p.File.Size)
            .ThenBy(p => p.File.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var groups = new List<DuplicateGroup>();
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

            var extras = new List<Photo>();
            for (int j = i + 1; j < photos.Count; j++)
            {
                if (similarity[j] is not { } s)
                    continue;
                taken[j] = true;
                extras.Add(photos[j] with { File = photos[j].File with { Similarity = s } });
            }
            if (extras.Count > 0)
                groups.Add(ToSimilarGroup(keep, extras));
        }
        return groups;
    }

    private static DuplicateGroup ToSimilarGroup(Photo best, List<Photo> extras)
    {
        var verdict = OriginalVerdict.Judge([best.File, .. extras.Select(p => p.File)]);
        if (verdict.Original is { } original && original.Path != best.File.Path)
        {
            var keep = extras.Single(p => p.File.Path == original.Path);
            var others = extras.Where(p => p != keep).Prepend(best)
                .Select(p => (Photo: p, Similarity: AreSeparateShots(keep, p) ? null : keep.Fingerprint.Match(p.Fingerprint)))
                .ToList();
            if (others.All(o => o.Similarity is not null))
                return new DuplicateGroup(DuplicateKind.Similar, keep.File with { Similarity = 1 },
                    others.Select(o => o.Photo.File with { Similarity = o.Similarity!.Value }).ToList()) { Verdict = verdict };
            verdict = new OriginalVerdict(null, "not all of these look like the one with complete camera data");
        }
        return new DuplicateGroup(DuplicateKind.Similar, best.File, extras.Select(p => p.File).ToList()) { Verdict = verdict };
    }

    private static bool AreSeparateShots(Photo a, Photo b) => a.TakenAt is { } x && b.TakenAt is { } y && x != y;

    private static async Task<Photo?> ReadPhotoAsync(DuplicateFile file, FfmpegTools ffmpeg, CancellationToken ct)
    {
        if (WithType(file) is not { Type.Kind: MediaKind.Photo } photo)
            return null;
        if (await ffmpeg.DecodeGrayAsync(photo.Path, photo.Type.Format, ImageFingerprint.Side, ct).ConfigureAwait(false) is not { } image)
            return null;
        if (ImageFingerprint.Create(image.Pixels, image.Width, image.Height) is not { } fingerprint)
            return null;

        var structure = await HealthChecker.CheckAsync(photo.Path, photo.Type, VerifyOptions.StructureOnly, ct).ConfigureAwait(false);
        bool hasShutterTime = DateResolver.TryFromMetadata(photo.Path, out var date, out var detail) && detail.EndsWith("Date/Time Original", StringComparison.Ordinal);
        var traces = PhotoTraces.Read(photo.Path, photo.Type);
        return new Photo(photo with { Width = image.Width, Height = image.Height, IsDamaged = image.HasErrors || structure.IsBroken, HasCaptureDate = hasShutterTime, HasLocation = traces.HasLocation, Origin = traces.Origin },
            fingerprint, hasShutterTime ? date : null);
    }

    private static DuplicateFile? WithType(DuplicateFile file)
    {
        try
        {
            var type = FileTypeDetector.Detect(file.Path);
            return type.Kind == MediaKind.Unknown ? null : file with { Type = type };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Hash(DuplicateFile file, long edgeBytes)
    {
        try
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Task<List<TOut>> SelectAsync<TOut>(List<DuplicateFile> files, Func<DuplicateFile, TOut?> select, string stage,
        int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct) where TOut : class =>
        SelectAsync(files, (f, _) => Task.FromResult(select(f)), stage, parallelism, progress, ct);

    private static async Task<List<TOut>> SelectAsync<TOut>(List<DuplicateFile> files, Func<DuplicateFile, CancellationToken, Task<TOut?>> select, string stage,
        int parallelism, IProgress<ProgressInfo>? progress, CancellationToken ct) where TOut : class
    {
        var results = new ConcurrentBag<TOut>();
        int done = 0;
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, async (file, token) =>
        {
            if (await select(file, token).ConfigureAwait(false) is { } result)
                results.Add(result);
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == files.Count)
                progress?.Report(new ProgressInfo(stage, n, files.Count, file.Path));
        }).ConfigureAwait(false);
        return results.ToList();
    }

    [GeneratedRegex(@"(\(\d+\)|[-_ ](copy|kopya)( ?\(\d+\))?|_\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyNamePattern();
}
