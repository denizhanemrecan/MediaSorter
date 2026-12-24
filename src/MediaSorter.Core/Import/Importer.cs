using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Import;

public sealed record ImportScan(SortPlan Plan, int Found, int InGallery, int RemovedEarlier);

public static class Importer
{
    private enum Standing
    {
        New,
        InGallery,
        RemovedEarlier
    }

    public static string? Refusal(string deviceRoot, SortOptions options)
    {
        if (!Directory.Exists(deviceRoot))
            return "The card or folder can't be reached.";
        var device = WithSeparator(deviceRoot);
        var target = WithSeparator(options.TargetRoot);
        if (target.StartsWith(device, PathRules.Comparison))
            return "The Gallery can't be on the card or folder it imports from.";
        return Planner.ArchiveFolders(options).Append(Planner.StateFolder).Append(Planner.PeopleFolder).Any(f => device.StartsWith(WithSeparator(Path.Combine(options.TargetRoot, f)), PathRules.Comparison))
            ? "This folder is already part of the Gallery."
            : null;
    }

    public static async Task<ImportScan> ScanAsync(Planner planner, SortOptions options, bool includeRemoved, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (options.Sources.Select(s => Refusal(s, options)).FirstOrDefault(r => r is not null) is { } refusal)
            throw new ArgumentException(refusal);

        progress?.Report(new ProgressInfo("Scanning", 0, 0));
        var archive = ArchiveIndex.Load(options, ct);
        var history = ImportHistory.Load(options.TargetRoot);
        var skipped = new List<SkippedFile>();
        var files = options.Sources.SelectMany(s => ImportDevice.At(s).EnumerateFiles(ct, skipped)).DistinctBy(f => f.FullName, PathRules.Comparer).ToList();

        var standings = new List<(FileInfo File, Standing Standing)>(files.Count);
        var recognised = new List<ImportRecord>();
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ProgressInfo("Comparing with the Gallery", standings.Count, files.Count, file.FullName));
                standings.Add((file, await CompareAsync(file, archive, history, recognised, ct).ConfigureAwait(false)));
            }
        }
        finally
        {
            archive.Save();
            if (recognised.Count > 0)
            {
                recognised.ForEach(history.Add);
                history.Save();
            }
        }

        var wanted = standings
            .Where(s => s.Standing == Standing.New || includeRemoved && s.Standing == Standing.RemovedEarlier)
            .Select(s => s.File.FullName)
            .ToList();
        var plan = await planner.BuildAsync(CopyOnly(options) with { Sources = wanted }, progress, ct).ConfigureAwait(false);
        var complete = new SortPlan { Options = plan.Options, Items = plan.Items, SkippedInScan = [.. plan.SkippedInScan, .. skipped] };
        return new ImportScan(complete, files.Count, standings.Count(s => s.Standing == Standing.InGallery), standings.Count(s => s.Standing == Standing.RemovedEarlier));
    }

    public static async Task<ExecutionResult> RunAsync(SortPlan plan, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (plan.Items.Any(i => i.Action == PlanAction.Move))
            throw new ArgumentException("An import only copies.", nameof(plan));

        var copies = new List<VerifiedCopy>();
        try
        {
            return await Executor.ExecuteAsync(plan, progress, ct, copies.Add).ConfigureAwait(false);
        }
        finally
        {
            if (copies.Count > 0)
                Remember(copies, plan.Options);
        }
    }

    public static SortOptions CopyOnly(SortOptions options) => options with
    {
        Move = false,
        SkipDuplicates = true,
        VerifyPhotosByDecoding = false,
        DeepVerifyVideos = false
    };

    private static async Task<Standing> CompareAsync(FileInfo file, ArchiveIndex archive, ImportHistory history, List<ImportRecord> recognised, CancellationToken ct)
    {
        var known = history.Find(file);
        var hash = known?.Hash;
        if (hash is null)
        {
            if (!archive.HasSize(file.Length) && !history.HasSize(file.Length))
                return Standing.New;
            try
            {
                hash = await ArchiveIndex.HashAsync(file.FullName, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Standing.New;
            }
        }

        var standing = await archive.ContainsAsync(file.Length, hash, ct).ConfigureAwait(false) ? Standing.InGallery
            : history.Contains(hash) ? Standing.RemovedEarlier
            : Standing.New;
        if (known is null && standing != Standing.New)
            recognised.Add(new ImportRecord(file.Name, file.Length, file.LastWriteTimeUtc, hash, null));
        return standing;
    }

    private static void Remember(List<VerifiedCopy> copies, SortOptions options)
    {
        var history = ImportHistory.Load(options.TargetRoot);
        var archive = ArchiveIndex.Load(options, CancellationToken.None);
        foreach (var (source, destination, hash, journal) in copies)
        {
            var copy = new FileInfo(destination);
            if (!copy.Exists)
                continue;
            history.Add(new ImportRecord(Path.GetFileName(source), copy.Length, copy.LastWriteTimeUtc, hash, Path.GetFileName(journal)));
            archive.Remember(destination, hash);
        }
        history.Save();
        archive.Save();
    }

    private static string WithSeparator(string path)
    {
        var full = Path.GetFullPath(path);
        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }
}
