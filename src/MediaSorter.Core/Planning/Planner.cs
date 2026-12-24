using System.Collections.Concurrent;
using System.Security.Cryptography;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Planning;

public sealed class Planner
{
    public const string StateFolder = ".mediasorter";
    public const string RecoveredFolder = "Recovered";
    public const string DuplicatesFolder = "Duplicates";
    public const string SetAsideFolder = "Set aside";
    public const string PeopleFolder = "People";

    private readonly Dictionary<string, byte[]> _hashCache = new(StringComparer.Ordinal);

    public async Task<SortPlan> BuildAsync(SortOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (LayoutTemplate.Validate(options.Template) is { } error)
            throw new ArgumentException(error, nameof(options));

        var target = Path.GetFullPath(options.TargetRoot);
        var managedRoots = ArchiveRoots(options, target)
            .Concat(new[] { StateFolder, RecoveredFolder, DuplicatesFolder, PeopleFolder }.Select(f => EnsureTrailingSeparator(Path.Combine(target, f))))
            .ToArray();

        progress?.Report(new ProgressInfo("Scanning", 0, 0));
        var skipped = new List<SkippedFile>();
        var files = EnumerateSources(options.Sources, managedRoots, ct, skipped);

        var ffmpeg = options.DeepVerifyVideos || options.VerifyPhotosByDecoding ? FfmpegTools.Locate(options.FfmpegDirectory) : null;
        var verify = new VerifyOptions(ffmpeg, options.VerifyPhotosByDecoding, options.DeepVerifyVideos);
        var blurDecoder = options.DetectBlur && options.VerifyPhotosByDecoding ? ffmpeg : null;
        bool usesCity = LayoutTemplate.UsesCity(options.Template);
        var infos = new ConcurrentBag<MediaInfo>();
        int done = 0;
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelism, CancellationToken = ct }, async (path, token) =>
        {
            var info = await AnalyzeAsync(path, verify, token).ConfigureAwait(false);
            if (usesCity)
                info = info.Located();
            infos.Add(options.DetectClutter ? await WithClutterAsync(info, blurDecoder, token).ConfigureAwait(false) : info);
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == files.Count)
                progress?.Report(new ProgressInfo("Analyzing", n, files.Count, path));
        }).ConfigureAwait(false);

        progress?.Report(new ProgressInfo("Planning", 0, infos.Count));
        if (ffmpeg is null)
            skipped.AddRange(infos.Where(i => NeedsDeepCheck(i, options)).Select(i => new SkippedFile(i.Path, i.Type, SkipStep.DeepCheck, SkipReason.NeedsFfmpeg)));
        var plan = Plan(infos, skipped, options, ct);
        progress?.Report(new ProgressInfo("Planned", plan.Items.Count, plan.Items.Count));
        return plan;
    }

    public SortPlan Replan(SortPlan plan, SortOptions options, CancellationToken ct)
    {
        var infos = plan.Items.Select(i => i.Media).ToArray();
        if (LayoutTemplate.UsesCity(options.Template))
            Parallel.For(0, infos.Length, new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelism, CancellationToken = ct }, i => infos[i] = infos[i].Located());
        return Plan(infos, plan.SkippedInScan, options, ct);
    }

    private static bool NeedsDeepCheck(MediaInfo info, SortOptions options) => info is { Error: null, Health.IsBroken: false }
        && (info.Type.Kind == MediaKind.Photo && options.VerifyPhotosByDecoding || info.Type.Kind == MediaKind.Video && options.DeepVerifyVideos);

    private SortPlan Plan(IReadOnlyCollection<MediaInfo> infos, IReadOnlyList<SkippedFile> skipped, SortOptions options, CancellationToken ct)
    {
        var target = Path.GetFullPath(options.TargetRoot);
        var existingBySize = IndexExisting(ArchiveRoots(options, target), ct);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<PlanItem>(infos.Count);
        var namer = options.Naming is { } naming ? new DateNamer(naming, existingBySize.Values.SelectMany(f => f)) : null;

        var ordered = infos
            .OrderBy(i => i.Health.IsBroken)
            .ThenBy(i => i.Clutter != ClutterKind.None)
            .ThenBy(i => i.Date.Source)
            .ThenBy(i => namer is null ? default : i.Date.Value)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var info in ordered)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(PlanOne(info, options, target, existingBySize, reserved, namer));
        }

        return new SortPlan { Options = options, Items = items.OrderBy(i => i.Media.Path, StringComparer.OrdinalIgnoreCase).ToList(), SkippedInScan = skipped };
    }

    internal static IEnumerable<string> ArchiveFolders(SortOptions options) =>
        [options.GalleryFolder, options.BrokenFolder, options.OtherFolder, options.JunkFolder, SetAsideFolder, DuplicatesFolder, RecoveredFolder];

    private static IEnumerable<string> ArchiveRoots(SortOptions options, string target) =>
        new[] { options.GalleryFolder, options.BrokenFolder, options.OtherFolder, options.JunkFolder, SetAsideFolder }
            .Select(f => EnsureTrailingSeparator(Path.Combine(target, f)));

    private static async Task<MediaInfo> WithClutterAsync(MediaInfo info, FfmpegTools? blurDecoder, CancellationToken ct)
    {
        if (info.Error is not null || info.Health.IsBroken)
            return info;
        try
        {
            return info with { Clutter = await ClutterDetector.DetectAsync(info.Path, info.Type, blurDecoder, ct).ConfigureAwait(false) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return info with { Skip = SkippedFile.From(info.Path, SkipStep.SetAside, ex, info.Type) };
        }
    }

    public static async Task<MediaInfo> AnalyzeAsync(string path, VerifyOptions verify, CancellationToken ct)
    {
        long size = 0;
        try
        {
            size = new FileInfo(path).Length;
            var type = FileTypeDetector.Detect(path);
            var date = DateResolver.Resolve(path, type);
            var health = type.Kind == MediaKind.Unknown
                ? HealthReport.Ok
                : await HealthChecker.CheckAsync(path, type, verify, ct).ConfigureAwait(false);
            var profile = type.Kind == MediaKind.Unknown || health.Defect == Defect.Corrupt
                ? await ContentProfiler.ProfileAsync(path, type, ct).ConfigureAwait(false)
                : ContentProfile.Unprofiled;
            return new MediaInfo(path, size, type, date, health, null, Classify(path, type, health, profile), profile.EmbeddedJpegs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var skip = SkippedFile.From(path, SkipStep.Check, ex);
            return new MediaInfo(path, size, FileType.Unknown, new ResolvedDate(DateTime.MinValue, DateSource.FileSystem, ""), HealthReport.Broken(skip.Explain()), skip.Explain()) { Skip = skip };
        }
    }

    private static Defect Classify(string path, FileType type, HealthReport health, ContentProfile profile)
    {
        if (profile.Defect != Defect.None)
            return profile.Defect;
        if (health.IsBroken)
            return health.Defect;
        return FileTypeDetector.ExtensionMatches(path, type) ? Defect.None : Defect.WrongExtension;
    }

    private PlanItem PlanOne(MediaInfo info, SortOptions o, string target, Dictionary<long, List<string>> existingBySize, HashSet<string> reserved, DateNamer? namer)
    {
        if (info.Error is not null)
            return new PlanItem(info, PlanAction.SkipError, PlanCategory.None, null, info.Error);

        if (info.Defect is Defect.Filled or Defect.Noise)
        {
            var junkFolder = Path.Combine(target, o.JunkFolder, info.Defect == Defect.Filled ? "Zero-filled" : "Noise");
            return o.Move
                ? new PlanItem(info, PlanAction.Move, PlanCategory.Junk, Reserve(Path.Combine(junkFolder, Path.GetFileName(info.Path)), reserved), info.Defect.Describe())
                : new PlanItem(info, PlanAction.SkipJunk, PlanCategory.Junk, null, info.Defect.Describe());
        }

        PlanCategory category;
        string folder;
        if (info.Defect == Defect.HiddenJpeg)
        {
            category = PlanCategory.Broken;
            folder = Path.Combine(target, o.BrokenFolder, "Hidden JPEGs");
        }
        else if (info.Type.Kind == MediaKind.Unknown)
        {
            if (!o.IncludeUnknown)
                return new PlanItem(info, PlanAction.SkipUnknown, PlanCategory.None, null, "not a recognized photo/video");
            category = PlanCategory.Other;
            folder = Path.Combine(target, o.OtherFolder);
        }
        else if (info.Health.IsBroken)
        {
            category = PlanCategory.Broken;
            folder = Path.Combine(target, o.BrokenFolder, info.Defect switch
            {
                Defect.Concatenated => "Mixed",
                _ => info.Type.Kind == MediaKind.Video ? "Videos" : "Photos"
            });
        }
        else
        {
            bool setAside = o.SetAside.Contains(info.Clutter) && !o.KeepInGallery.Contains(info.Path);
            category = setAside ? PlanCategory.SetAside : PlanCategory.Gallery;
            folder = Path.Combine(target, setAside ? Path.Combine(SetAsideFolder, info.Clutter.FolderName()) : o.GalleryFolder,
                LayoutTemplate.Expand(o.Template, info.Date.Value, info.Type.Kind, info.Date.Source, info.Type.Format, info.Place?.City ?? ""));
        }

        if (o.SkipDuplicates && FindDuplicate(info, existingBySize) is { } duplicateOf)
            return new PlanItem(info, PlanAction.SkipDuplicate, category, null, $"duplicate of {duplicateOf}");

        var notes = new List<string>();
        var fileName = Path.GetFileName(info.Path);
        if (o.FixExtensions && info.Type.Kind != MediaKind.Unknown && !FileTypeDetector.ExtensionMatches(info.Path, info.Type))
        {
            var fixedName = Path.GetFileNameWithoutExtension(info.Path) + info.Type.Extension;
            notes.Add($"extension {Path.GetExtension(info.Path)} -> {info.Type.Extension}");
            fileName = fixedName;
        }
        if (namer is not null && category == PlanCategory.Gallery && Path.HasExtension(fileName))
        {
            if (info.Date.IsCaptureDate)
                fileName = namer.NameFor(info, folder) + Path.GetExtension(fileName);
            else
                notes.Add("no capture date, name kept");
        }
        if (info.Health.IsBroken)
            notes.Add(info.Health.Reason);
        if (category == PlanCategory.SetAside)
            notes.Add(info.Clutter.Describe());
        if ((category is PlanCategory.Gallery or PlanCategory.SetAside) && LayoutTemplate.UsesCity(o.Template) && info.Place?.Explain(info.Type) is { Length: > 0 } noCity)
            notes.Add(noCity);
        if (info.EmbeddedJpegs > 0)
            notes.Add($"{info.EmbeddedJpegs} embedded JPEG(s)");

        var destination = Reserve(Path.Combine(folder, fileName), reserved);
        if (!existingBySize.TryGetValue(info.Size, out var bucket))
            existingBySize[info.Size] = bucket = [];
        bucket.Add(info.Path);

        return new PlanItem(info, o.Move ? PlanAction.Move : PlanAction.Copy, category, destination, string.Join("; ", notes));
    }

    private string? FindDuplicate(MediaInfo info, Dictionary<long, List<string>> bySize)
    {
        if (info.Size == 0 || !bySize.TryGetValue(info.Size, out var candidates))
            return null;
        var hash = Hash(info.Path);
        if (hash is null)
            return null;
        foreach (var candidate in candidates)
            if (Hash(candidate) is { } other && other.AsSpan().SequenceEqual(hash))
                return candidate;
        return null;
    }

    private byte[]? Hash(string path)
    {
        if (_hashCache.TryGetValue(path, out var cached))
            return cached;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            var hash = SHA256.HashData(fs);
            _hashCache[path] = hash;
            return hash;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string Reserve(string desired, HashSet<string> reserved)
    {
        var dir = Path.GetDirectoryName(desired)!;
        var stem = Path.GetFileNameWithoutExtension(desired);
        var ext = Path.GetExtension(desired);
        var candidate = desired;
        for (int n = 1; reserved.Contains(candidate) || File.Exists(candidate); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        reserved.Add(candidate);
        return candidate;
    }

    internal static List<string> EnumerateSources(IEnumerable<string> sources, string[] excludedRoots, CancellationToken ct, ICollection<SkippedFile>? skipped = null)
    {
        var seen = new HashSet<string>(PathRules.Comparer);
        var result = new List<string>();
        foreach (var source in sources)
        {
            var root = Path.GetFullPath(source);
            if (File.Exists(root))
            {
                if (seen.Add(root)) result.Add(root);
                continue;
            }
            if (!System.IO.Directory.Exists(root))
            {
                skipped?.Add(SkippedFile.Folder(root, SkipReason.Missing));
                continue;
            }
            foreach (var file in FolderReader.ReadTree([new DirectoryInfo(root)], skipped, IsWanted, ct))
                if (seen.Add(file.FullName))
                    result.Add(file.FullName);
        }
        return result;

        bool IsWanted(FileSystemInfo entry) =>
            !excludedRoots.Any(r => (entry is DirectoryInfo ? EnsureTrailingSeparator(entry.FullName) : entry.FullName).StartsWith(r, PathRules.Comparison))
            && entry.Name is not ("desktop.ini" or "Thumbs.db" or ".DS_Store");
    }

    private static Dictionary<long, List<string>> IndexExisting(IEnumerable<string> roots, CancellationToken ct)
    {
        var index = new Dictionary<long, List<string>>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var root in roots)
        {
            if (!System.IO.Directory.Exists(root))
                continue;
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (!index.TryGetValue(file.Length, out var bucket))
                    index[file.Length] = bucket = [];
                bucket.Add(file.FullName);
            }
        }
        return index;
    }

    private static string EnsureTrailingSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
}
