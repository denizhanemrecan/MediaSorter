using System.Globalization;
using System.Text.Json;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Import;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.People;
using MediaSorter.Core.Places;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Recovery;
using MediaSorter.Core.Semantic;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

try
{
    return args.FirstOrDefault()?.ToLowerInvariant() switch
    {
        "inspect" => await Inspect(args.Skip(1).ToArray(), cts.Token),
        "plan" => await Sort(args.Skip(1).ToArray(), execute: false, cts.Token),
        "run" => await Sort(args.Skip(1).ToArray(), execute: true, cts.Token),
        "duplicates" => await Duplicates(args.Skip(1).ToArray(), cts.Token),
        "import" => await Import(args.Skip(1).ToArray(), cts.Token),
        "inbox" => await Inbox(args.Skip(1).ToArray(), cts.Token),
        "people" => await People(args.Skip(1).ToArray(), cts.Token),
        "undo" => await Undo(args.Skip(1).ToArray(), cts.Token),
        "recover" => await Recover(args.Skip(1).ToArray(), cts.Token),
        "index" => await Index(args.Skip(1).ToArray(), cts.Token),
        "search" => Search(args.Skip(1).ToArray()),
        "similar" => Similar(args.Skip(1).ToArray(), cts.Token),
        _ => Usage()
    };
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

static int Usage()
{
    Console.WriteLine("""
        mediasorter inspect <file>...
        mediasorter plan    --source <dir> [--source <dir>...] --target <dir> [options]
        mediasorter run     --source <dir> [--source <dir>...] --target <dir> [options]
        mediasorter duplicates <dir>... [--no-similar] [--move] [--target <dir>]
                            lists identical files, photos and videos with 100% equal content but different
                            file info, and photos and videos that look the same (a guess)
                            --move sets identical copies aside in <target>/Duplicates (default target: first dir);
                            the other two are only listed. "undo --target <dir>" puts the files back
        mediasorter import  [--from <dir>] --target <dir> [--dry-run] [--include-removed] [--set-aside <k>] [--rename <s>] [--cities]
                            copies only what <target> doesn't have yet from a memory card or folder;
                            nothing on it is changed. Without --from it uses the connected card.
                            Files you removed after an earlier import are skipped unless --include-removed
        mediasorter inbox   --inbox <dir> --target <dir> [--set-aside <k>] [--rename <s>] [--cities]
                            one pass: moves finished photos and videos from the inbox into <target>/Gallery
        mediasorter people  <dir>...
                            looks for faces and lists the people found, with a number for each. Nothing is moved,
                            and faces and names stay on this computer
        mediasorter people  --list | --name <number> <name> | --copy <name|number> --target <dir> | --forget
                            --name gives a person a name; the same name joins two groups
                            --copy copies that person's files to <target>/People/<name>
                            --forget deletes all saved faces and names, never your files
        mediasorter undo    --target <dir> [--journal <file>] [--inbox-run]
                            --inbox-run undoes the last inbox pass instead of the last run
        mediasorter recover <file|dir>... [--out-dir <dir>] [--fps <rate>] [--size <WxH>] [--rotate 90|180|270]
                            videos: rebuild moov-less H.264 MP4/MOV
                            photos: extract embedded preview + intact top region of damaged JPEGs
        mediasorter index   <dir> [--models <dir>]
                            build or refresh the CLIP image index in <dir>/.mediasorter
        mediasorter search  <dir> <query> [--top 20] [--json] [--models <dir>]
                            natural-language photo search, e.g. "sunset at the beach"
        mediasorter search  <dir> --like <photo> [--top 20] [--json]
                            photos that look like the given one
        mediasorter similar <dir> [--threshold 0.95] [--json]
                            near-duplicate pairs (bursts, re-saves, edits)

        options:
          --template <t>     folder layout, default "{Year}/{Kind}/{Month}"
                             tokens: {Year} {Month} {MonthNum} {MonthName} {Day} {Kind} {Source} {Format} {City}
          --cities           a city folder under the month, from the location in the file; files without one
                             stay in the month folder. City list: GeoNames, CC BY 4.0
          --rename <s>       name photos and videos by their date (files without one keep their name):
                             day "14 Jan 2016 11.52", month "14 January 2016 11.52", year "2016-01-14 11.52"
          --name-text <t>    your own text in front of the date, with --rename
          --no-time          leave the time out, with --rename
          --move             move instead of copy
          --keep-extensions  don't fix extensions that don't match the real format
          --keep-duplicates  don't skip byte-identical files
          --include-unknown  copy unrecognized files into Other/
          --no-video-verify  skip keyframe decode of videos (faster, misses corrupt video data)
          --no-photo-verify  skip full decode of photos (faster, misses corrupt image data)
          --set-aside <k>    keep these out of Gallery, in "Set aside": all, or a list of
                             screenshot,whatsapp,blurry (blurry is a guess)
          --report           also print a report of skipped formats without names or folders, to submit yourself
          --ffmpeg <dir>     directory containing ffmpeg/ffprobe
        """);
    return 1;
}

static async Task<int> Inspect(string[] files, CancellationToken ct)
{
    var verify = new VerifyOptions(FfmpegTools.Locate(), DecodePhotos: true, ProbeVideos: true);
    foreach (var file in files)
    {
        var info = await Planner.AnalyzeAsync(Path.GetFullPath(file), verify, ct);
        Console.WriteLine(file);
        Console.WriteLine($"  type    : {info.Type.Kind} / {info.Type.Format} (expected extension {info.Type.Extension}{(FileTypeDetector.ExtensionMatches(file, info.Type) ? "" : ", MISMATCH")})");
        Console.WriteLine($"  date    : {info.Date.Value:yyyy-MM-dd HH:mm:ss} from {info.Date.Source} ({info.Date.Detail})");
        Console.WriteLine($"  location: {(MediaLocation.Read(file, info.Type) is { } place ? FormattableString.Invariant($"{place.Latitude:0.####}, {place.Longitude:0.####}") + (CityFinder.Bundled.Find(place) is { } city ? $" ({city})" : "") : "none")}");
        if (info.Type.Describe() is { Length: > 0 } limits)
            Console.WriteLine($"  limits  : {limits}");
        Console.WriteLine($"  health  : {(info.Health.IsBroken ? "BROKEN - " + info.Health.Reason : "ok")}");
        if (info.Defect != Defect.None)
            Console.WriteLine($"  defect  : {info.Defect.Describe()}{(info.EmbeddedJpegs > 0 ? $", {info.EmbeddedJpegs} embedded JPEG(s)" : "")}");
    }
    return 0;
}

static async Task<int> Sort(string[] args, bool execute, CancellationToken ct)
{
    var a = new Args(args);
    var options = new SortOptions
    {
        Sources = a.All("--source"),
        TargetRoot = a.Required("--target"),
        Template = LayoutOf(a, LayoutTemplate.Default),
        Naming = ParseNaming(a),
        Move = a.Has("--move"),
        FixExtensions = !a.Has("--keep-extensions"),
        SkipDuplicates = !a.Has("--keep-duplicates"),
        IncludeUnknown = a.Has("--include-unknown"),
        DeepVerifyVideos = !a.Has("--no-video-verify"),
        VerifyPhotosByDecoding = !a.Has("--no-photo-verify"),
        DetectClutter = a.Has("--set-aside"),
        SetAside = ParseClutter(a.Value("--set-aside")),
        FfmpegDirectory = a.Value("--ffmpeg")
    };
    if (options.Sources.Count == 0)
        throw new ArgumentException("At least one --source is required.");

    var progress = new ConsoleProgress();
    var plan = await new Planner().BuildAsync(options, progress, ct);
    progress.Finish();

    foreach (var item in plan.Items)
    {
        var dest = item.Destination is null ? "" : Path.GetRelativePath(options.TargetRoot, item.Destination);
        Console.WriteLine($"{item.Action,-14} {item.Media.Date.Value:yyyy-MM-dd} {item.Media.Date.Source,-10} {Path.GetFileName(item.SourcePath)} -> {dest} {(item.Note.Length > 0 ? "[" + item.Note + "]" : "")}");
    }
    Console.WriteLine();
    Console.WriteLine($"gallery {plan.Count(PlanCategory.Gallery)}, set aside {plan.Count(PlanCategory.SetAside)}, broken {plan.Count(PlanCategory.Broken)}, other {plan.Count(PlanCategory.Other)}, " +
                      $"duplicates {plan.Count(PlanAction.SkipDuplicate)}, unknown {plan.Count(PlanAction.SkipUnknown)}, errors {plan.Count(PlanAction.SkipError)}, " +
                      $"wrong extension {plan.Count(Defect.WrongExtension)}, mixed {plan.Count(Defect.Concatenated)}, zero-filled {plan.Count(Defect.Filled)}, " +
                      $"noise {plan.Count(Defect.Noise)}, hidden JPEGs {plan.Count(Defect.HiddenJpeg)}, " +
                      $"{plan.ActionableBytes / 1024.0 / 1024.0:N1} MB to {(options.Move ? "move" : "copy")}");

    PrintSkipped(plan.Skipped, a);
    if (!execute)
        return 0;

    var result = await Executor.ExecuteAsync(plan, progress, ct);
    progress.Finish();
    PrintSkipped(result.Skipped, a);
    Console.WriteLine($"done: {result.Succeeded} ok, {result.Failed} failed. journal: {result.JournalPath}");
    return result.Failed == 0 ? 0 : 3;
}

static async Task<int> Import(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    var options = Importer.CopyOnly(new SortOptions
    {
        Sources = [a.Value("--from") ?? OnlyConnectedCard()],
        TargetRoot = a.Required("--target"),
        Template = LayoutOf(a, LayoutTemplate.KindFirst),
        Naming = ParseNaming(a),
        DetectClutter = a.Has("--set-aside"),
        SetAside = ParseClutter(a.Value("--set-aside"))
    });

    var progress = new ConsoleProgress();
    var scan = await Importer.ScanAsync(new Planner(), options, a.Has("--include-removed"), progress, ct);
    progress.Finish();
    foreach (var item in scan.Plan.Items.Where(i => i.IsActionable))
        Console.WriteLine($"{Path.GetFileName(item.SourcePath)} -> {Path.GetRelativePath(options.TargetRoot, item.Destination!)}");
    Console.WriteLine($"found {scan.Found}, new {scan.Plan.Items.Count(i => i.IsActionable)}, already there {scan.InGallery}, removed earlier {scan.RemovedEarlier}, " +
                      $"{scan.Plan.ActionableBytes / 1024.0 / 1024.0:N1} MB to copy");
    PrintSkipped(scan.Plan.Skipped, a);
    if (a.Has("--dry-run") || !scan.Plan.Items.Any(i => i.IsActionable))
        return 0;

    var result = await Importer.RunAsync(scan.Plan, progress, ct);
    progress.Finish();
    PrintSkipped(result.Skipped, a);
    Console.WriteLine($"done: {result.Succeeded} ok, {result.Failed} failed. journal: {result.JournalPath}");
    return result.Failed == 0 ? 0 : 3;
}

static string OnlyConnectedCard()
{
    var cards = ImportDevice.FindConnected();
    return cards.Count switch
    {
        1 => cards[0].Root,
        0 => throw new ArgumentException("No memory card with photos found. Use --from <dir>."),
        _ => throw new ArgumentException($"More than one card found ({string.Join(", ", cards.Select(c => c.Root))}). Choose with --from <dir>.")
    };
}

static string LayoutOf(Args a, string standard)
{
    var template = a.Value("--template") ?? standard;
    return a.Has("--cities") ? LayoutTemplate.WithCity(template) : template;
}

static FileNaming? ParseNaming(Args a) => a.Value("--rename")?.ToLowerInvariant() switch
{
    null => null,
    "day" => NamingWith(a, DateNameStyle.DayFirst),
    "month" => NamingWith(a, DateNameStyle.LongMonth),
    "year" => NamingWith(a, DateNameStyle.YearFirst),
    var other => throw new ArgumentException($"Unknown --rename style {other}. Use day, month or year.")
};

static FileNaming NamingWith(Args a, DateNameStyle style) => new(style, !a.Has("--no-time"), a.Value("--name-text") ?? "");

static IReadOnlySet<ClutterKind> ParseClutter(string? value)
{
    if (value is null)
        return new HashSet<ClutterKind>();
    if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
        return ClutterText.Kinds.ToHashSet();
    return value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(name => ClutterText.Kinds.FirstOrDefault(k => k.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) is var kind and not ClutterKind.None
            ? kind
            : throw new ArgumentException($"Unknown --set-aside group {name}."))
        .ToHashSet();
}

static async Task<int> Duplicates(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    if (a.Positional.Count == 0)
        throw new ArgumentException("duplicates needs at least one directory.");
    if (a.Positional.FirstOrDefault(p => !Directory.Exists(p)) is { } missing)
        throw new ArgumentException($"{missing} is not a directory.");
    var options = new DuplicateOptions
    {
        Sources = a.Positional,
        TargetRoot = a.Value("--target") ?? a.Positional[0],
        FindSimilar = !a.Has("--no-similar"),
        FfmpegDirectory = a.Value("--ffmpeg")
    };
    var progress = new ConsoleProgress();
    var report = await DuplicateFinder.FindAsync(options, progress, ct);
    progress.Finish();

    foreach (var group in report.Exact.Concat(report.SamePixels).Concat(report.Similar))
    {
        Console.WriteLine(group.Kind switch
        {
            DuplicateKind.Exact => "IDENTICAL",
            DuplicateKind.SamePixels => "SAME CONTENT (picture and sound 100% equal, file info differs)",
            _ => "SIMILAR (check by eye)"
        });
        if (group.Verdict is { } verdict)
            Console.WriteLine($"  {(verdict.IsStrong ? "original: strong evidence" : "original: not certain")} ({verdict.Reason})");
        Console.WriteLine($"  keep   {Describe(group.Keep)}{Origin(group, group.Keep)}");
        foreach (var extra in group.Extras)
            Console.WriteLine($"  extra  {Describe(extra)}{(group.Kind == DuplicateKind.Similar ? $" {extra.Similarity:P1}" : "")}{Origin(group, extra)}{Reason(group, extra)}");
    }
    Console.WriteLine();
    Console.WriteLine($"{report.FilesScanned} files. identical: {report.Exact.Sum(g => g.Extras.Count)} extra in {report.Exact.Count} groups, {report.Exact.Sum(g => g.ExtraBytes) / 1024.0 / 1024.0:N1} MB. " +
                      (report.SimilarSkippedReason is { } reason
                          ? $"similar: not checked ({reason})"
                          : $"same content: {report.SamePixels.Sum(g => g.Extras.Count)} in {report.SamePixels.Count} groups. similar: {report.Similar.Sum(g => g.Extras.Count)} in {report.Similar.Count} groups"));
    PrintSkipped(report.Skipped, a);

    if (!a.Has("--move") || report.Exact.Count == 0)
        return 0;
    var result = await DuplicateMover.MoveAsync(report.Exact.SelectMany(g => g.Moves).ToList(), options.TargetRoot, progress, ct);
    progress.Finish();
    PrintSkipped(result.Skipped, a);
    Console.WriteLine($"moved: {result.Succeeded} ok, {result.Failed} failed. journal: {result.JournalPath}");
    return result.Failed == 0 ? 0 : 3;

    static string Origin(DuplicateGroup group, DuplicateFile f) => group.Verdict is null ? "" : $" [{f.Origin.Describe()}]";

    static string Reason(DuplicateGroup group, DuplicateFile f) =>
        group.Kind == DuplicateKind.Exact ? "" : $"{Environment.NewLine}         {SizeReason.Explain(f, group.Keep, group.Kind).Summary}";

    static string Describe(DuplicateFile f) =>
        $"{f.Path} ({(f.Width > 0 ? $"{f.Width}x{f.Height}, " : "")}{f.Size / 1024.0:N0} KB{(f.HasCaptureDate ? ", date" : "")}{(f.HasLocation ? ", location" : "")}{(f.IsDamaged ? ", damaged" : "")})";
}

static async Task<int> Inbox(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    var progress = new ConsoleProgress();
    var result = await InboxSorter.RunAsync(new InboxJob(a.Required("--inbox"), a.Required("--target")) { Naming = ParseNaming(a), CityFolders = a.Has("--cities"), SetAside = ParseClutter(a.Value("--set-aside")) }, InboxSorter.InteractiveSettle, waitForSettle: true, maxParallelism: 2, progress, ct);
    progress.Finish();
    PrintSkipped(result.Skipped ?? [], a);
    if (result.Problem is not null)
        throw new ArgumentException(result.Problem);
    Console.WriteLine($"gallery {result.Sorted}, set aside {result.SetAside}, duplicates {result.Duplicates}, broken {result.Broken}, still arriving {result.Waiting}, damaged and waiting {result.Damaged}, left alone {result.LeftAlone}");
    return result.Skipped is { Count: > 0 } ? 3 : 0;
}

static async Task<int> People(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    if (a.Has("--forget"))
    {
        PeopleLibrary.DeleteAll();
        Console.WriteLine("All saved faces and names are deleted.");
        return 0;
    }
    var library = PeopleLibrary.Load();
    if (a.Value("--name") is { } number)
    {
        library.Name(PersonIn(library, number).Id, string.Join(' ', a.Positional));
        library.Save();
    }
    else if (a.Value("--copy") is { } wanted)
    {
        var progress = new ConsoleProgress();
        var copy = await PeopleCopier.CopyAsync(PersonIn(library, wanted), a.Required("--target"), progress, ct);
        progress.Finish();
        PrintSkipped(copy.Result.Skipped, a);
        Console.WriteLine($"copied: {copy.Result.Succeeded} ok, {copy.Result.Failed} failed, {copy.AlreadyThere} already there -> {copy.Folder}");
        return copy.Result.Failed == 0 ? 0 : 3;
    }
    else if (!a.Has("--list"))
    {
        if (a.Positional.Count == 0)
            throw new ArgumentException("people needs at least one directory, or --list, --name, --copy or --forget.");
        if (a.Positional.FirstOrDefault(p => !Directory.Exists(p)) is { } missing)
            throw new ArgumentException($"{missing} is not a directory.");
        var progress = new ConsoleProgress();
        using var reader = new FaceReader(FaceReader.Locate() ?? throw new ArgumentException("The face files that belong to MediaSorter are missing."));
        var result = await PeopleScan.RunAsync(library, a.Positional, FfmpegTools.Locate(a.Value("--ffmpeg")), reader, progress, ct);
        progress.Finish();
        PrintSkipped(result.Skipped, a);
        Console.WriteLine($"{result.Looked} new files looked at, faces in {result.WithFaces}, {result.Unchanged} already known");
    }
    foreach (var person in library.People)
        Console.WriteLine($"{person.Id,5}  {person.Files.Count,6} files  {(person.IsNamed ? person.Name : "(no name)")}");
    return 0;
}

static Person PersonIn(PeopleLibrary library, string wanted) =>
    library.People.FirstOrDefault(p => p.IsNamed && string.Equals(p.Name, wanted, StringComparison.CurrentCultureIgnoreCase))
    ?? (int.TryParse(wanted, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? library.Find(id) : null)
    ?? throw new ArgumentException($"No person {wanted}. Use 'mediasorter people --list'.");

static void PrintSkipped(IEnumerable<SkippedFile> skipped, Args a)
{
    var files = skipped.ToList();
    foreach (var group in SkipGroup.Of(files))
    {
        Console.Error.WriteLine($"skipped: {group.Explain()} ({group.Formats})");
        foreach (var file in group.Files.Where(f => f.Reason != SkipReason.NeedsFfmpeg))
            Console.Error.WriteLine($"  {file.Path}{(file.Detail is null ? "" : $" [{file.Detail}]")}");
    }
    if (!a.Has("--report") || !SkipReport.IsUseful(files))
        return;
    var report = SkipReport.Create(files);
    Console.WriteLine($"report, not sent. Submit it yourself, it will be public: {report.IssuePage}");
    Console.WriteLine($"{report.Title}{Environment.NewLine}{report.Body}");
}

static async Task<int> Undo(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    var journal = a.Value("--journal") ?? Executor.LatestJournal(a.Required("--target"), inbox: a.Has("--inbox-run"))
                  ?? throw new ArgumentException("No journal found.");
    var progress = new ConsoleProgress();
    var result = await Executor.UndoAsync(journal, progress, ct);
    progress.Finish();
    PrintSkipped(result.Skipped, a);
    Console.WriteLine($"undone: {result.Succeeded}, failed: {result.Failed}");
    return result.Failed == 0 ? 0 : 3;
}

static async Task<int> Recover(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    if (a.Positional.Count == 0)
        throw new ArgumentException("recover needs at least one file or directory.");
    var ffmpeg = FfmpegTools.Locate(a.Value("--ffmpeg")) ?? throw new ArgumentException("ffmpeg/ffprobe not found. Install ffmpeg or pass --ffmpeg <dir>.");

    (int, int)? size = null;
    if (a.Value("--size") is { } s)
    {
        var parts = s.Split('x', 'X');
        size = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }
    var videoOptions = new RecoveryOptions
    {
        FrameRate = a.Value("--fps") is { } fps ? double.Parse(fps, CultureInfo.InvariantCulture) : null,
        Resolution = size,
        RotateClockwise = a.Value("--rotate") is { } rot ? int.Parse(rot, CultureInfo.InvariantCulture) : 0
    };

    var skipped = new List<SkippedFile>();
    var inputs = MediaFiles.Find(a.Positional, SkipStep.Recover, skipped, ct);
    var outDir = a.Value("--out-dir");
    var photoRecovery = new PhotoRecovery(ffmpeg);
    var videoRecovery = new VideoRecovery(ffmpeg);
    int ok = 0;
    var gate = new object();

    var verify = new VerifyOptions(ffmpeg, DecodePhotos: true, ProbeVideos: false);
    int healthy = 0;
    await Parallel.ForEachAsync(inputs.Where(i => i.Type.Kind == MediaKind.Photo), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2), CancellationToken = ct }, async (input, token) =>
        await Attempt(input, async () =>
        {
            if (!(await HealthChecker.CheckAsync(input.Path, input.Type, verify, token)).IsBroken)
            {
                Interlocked.Increment(ref healthy);
                return;
            }
            var result = await photoRecovery.RecoverAsync(input.Path, Path.Combine(OutputOf(input), "Photos"), token);
            Report(input, result.Success, $"{Path.GetFileName(input.Path)}: {result.Message}", result.Message);
        }));
    if (healthy > 0)
        Console.WriteLine($"skipped {healthy} healthy photos");

    foreach (var input in inputs.Where(i => i.Type.Kind == MediaKind.Video))
        await Attempt(input, async () =>
        {
            var output = Path.Combine(OutputOf(input), "Videos", Path.GetFileNameWithoutExtension(input.Path) + "_recovered.mp4");
            var result = await videoRecovery.RecoverAsync(input.Path, output, videoOptions, new Progress<string>(Console.WriteLine), ct);
            Report(input, result.Success, result.OutputPath ?? "", result.Message);
        });

    PrintSkipped(skipped, a);
    Console.WriteLine($"recovered {ok}, nothing salvageable {skipped.Count(s => s.Reason == SkipReason.NothingUsable)}, skipped {skipped.Count(s => s.Reason != SkipReason.NothingUsable)}");
    return ok > 0 || skipped.Count == 0 ? 0 : 4;

    string OutputOf(MediaFile input) => outDir ?? Path.Combine(Path.GetDirectoryName(input.Path)!, "Recovered");

    void Report(MediaFile input, bool success, string saved, string message)
    {
        lock (gate)
        {
            if (success)
            {
                ok++;
                Console.WriteLine($"OK   {saved}");
            }
            else
            {
                skipped.Add(new SkippedFile(input.Path, input.Type, SkipStep.Recover, SkipReason.NothingUsable, message));
            }
        }
    }

    async Task Attempt(MediaFile input, Func<Task> recover)
    {
        try
        {
            await recover();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (gate)
                skipped.Add(SkippedFile.From(input.Path, SkipStep.Recover, ex, input.Type));
        }
    }
}

static ClipEncoder OpenEncoder(Args a) =>
    new(ClipEncoder.Locate(a.Value("--models")) ?? throw new ArgumentException("CLIP models not found. Run the download-models script in tools or pass --models <dir>."),
        FfmpegTools.Locate(a.Value("--ffmpeg")) ?? throw new ArgumentException("ffmpeg not found. Install ffmpeg or pass --ffmpeg <dir>."));

static string RootArg(Args a) => a.Positional.FirstOrDefault() is { } dir && Directory.Exists(dir)
    ? Path.GetFullPath(dir)
    : throw new ArgumentException("First argument must be an existing directory.");

static async Task<int> Index(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    var root = RootArg(a);
    using var encoder = OpenEncoder(a);
    var index = EmbeddingIndex.Load(root);
    var progress = new ConsoleProgress();
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var result = await index.UpdateAsync(encoder, progress, ct);
    progress.Finish();
    index.Save();
    PrintSkipped(result.Skipped, a);
    Console.WriteLine($"indexed {result.Added} new, {result.Unchanged} unchanged, {result.Removed} removed, {result.Skipped.Count} skipped " +
                      $"({index.Count} total, {watch.Elapsed.TotalSeconds:N1}s) -> {index.FilePath}");
    return 0;
}

static int Search(string[] args)
{
    var a = new Args(args);
    var root = RootArg(a);
    var top = a.Value("--top") is { } t ? int.Parse(t, CultureInfo.InvariantCulture) : 20;
    var index = EmbeddingIndex.Load(root);
    if (index.Count == 0)
        throw new ArgumentException($"No index in {root}. Run 'mediasorter index' first.");

    IReadOnlyList<SearchHit> hits;
    if (a.Value("--like") is { } like)
    {
        hits = index.MoreLike(Path.GetRelativePath(root, Path.GetFullPath(like)), top);
    }
    else
    {
        var query = string.Join(' ', a.Positional.Skip(1));
        if (query.Length == 0)
            throw new ArgumentException("search needs a query or --like <photo>.");
        using var encoder = OpenEncoder(a);
        hits = index.Search(encoder.EncodeText(query), top);
    }

    if (a.Has("--json"))
        Console.WriteLine(JsonSerializer.Serialize(hits));
    else
        foreach (var hit in hits)
            Console.WriteLine($"{hit.Score:F3}  {hit.Path}");
    return 0;
}

static int Similar(string[] args, CancellationToken ct)
{
    var a = new Args(args);
    var root = RootArg(a);
    var threshold = a.Value("--threshold") is { } t ? float.Parse(t, CultureInfo.InvariantCulture) : 0.95f;
    var index = EmbeddingIndex.Load(root);
    if (index.Count == 0)
        throw new ArgumentException($"No index in {root}. Run 'mediasorter index' first.");

    var pairs = index.NearDuplicates(threshold, ct);
    if (a.Has("--json"))
        Console.WriteLine(JsonSerializer.Serialize(pairs));
    else
        foreach (var p in pairs)
            Console.WriteLine($"{p.Score:F3}  {p.First}  <->  {p.Second}");
    Console.Error.WriteLine($"{pairs.Count} pairs at >= {threshold:F2}");
    return 0;
}

sealed class Args
{
    private readonly List<(string Key, string? Value)> _named = [];
    public List<string> Positional { get; } = [];

    private static readonly HashSet<string> Switches = ["--move", "--cities", "--keep-extensions", "--keep-duplicates", "--include-unknown", "--no-video-verify", "--no-photo-verify", "--no-similar", "--inbox-run", "--json", "--dry-run", "--include-removed", "--no-time", "--report", "--list", "--forget"];

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                Positional.Add(args[i]);
            else if (Switches.Contains(args[i]))
                _named.Add((args[i], null));
            else if (i + 1 < args.Length)
                _named.Add((args[i], args[++i]));
            else
                throw new ArgumentException($"{args[i]} needs a value.");
        }
    }

    public bool Has(string key) => _named.Any(n => n.Key == key);
    public string? Value(string key) => _named.LastOrDefault(n => n.Key == key).Value;
    public List<string> All(string key) => _named.Where(n => n.Key == key && n.Value is not null).Select(n => n.Value!).ToList();
    public string Required(string key) => Value(key) ?? throw new ArgumentException($"{key} is required.");
}

sealed class ConsoleProgress : IProgress<ProgressInfo>
{
    private readonly object _gate = new();
    private string _last = "";

    public void Report(ProgressInfo value)
    {
        lock (_gate)
        {
            var line = value.Total > 0 ? $"{value.Stage} {value.Done}/{value.Total}" : value.Stage;
            if (line == _last || Console.IsOutputRedirected)
                return;
            _last = line;
            Console.Write($"\r{line,-60}");
        }
    }

    public void Finish()
    {
        if (!Console.IsOutputRedirected)
            Console.WriteLine();
    }
}
