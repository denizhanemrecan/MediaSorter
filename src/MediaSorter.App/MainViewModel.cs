using System.Collections.ObjectModel;
using Avalonia.Collections;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Import;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Recovery;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed record LayoutOption(string Label, string? Template)
{
    public bool IsCustom => Template is null;
    public override string ToString() => Label;
}

public sealed partial class MainViewModel : ObservableObject
{
    public static readonly int[] Rotations = [0, 90, 180, 270];

    public static readonly IReadOnlyList<LayoutOption> LayoutOptions =
    [
        new("Year › Photos / Videos › Month", LayoutTemplate.Default),
        new("Taken / Modified › Year › Photos / Videos › Month", LayoutTemplate.BySource),
        new("Gallery: Photos / Videos › Year › Month", LayoutTemplate.KindFirst),
        new("Year › Month › Photos / Videos", "{Year}/{Month}/{Kind}"),
        new("Year › Photos / Videos", "{Year}/{Kind}"),
        new("Custom…", null)
    ];

    private static readonly DateTime PreviewDate = new(2008, 3, 14);

    private readonly IFolderAccess _folders;
    private readonly ThumbnailSource _thumbnails;
    private CancellationTokenSource? _cts;
    private SortPlan? _plan;

    public MainViewModel(IFolderAccess folders, IInboxSchedule schedule, Func<IReadOnlyList<ImportDevice>> findDevices)
    {
        _findDevices = findDevices;
        _folders = folders;
        Inbox = new InboxViewModel(schedule, folders);
        RowsView = new DataGridCollectionView(Rows) { Filter = o => o is PlanRow row && IsVisible(row) };
        WireFlow();
        Ffmpeg = FfmpegTools.Locate();
        _thumbnails = new ThumbnailSource(Ffmpeg);
        Log(Ffmpeg is null
            ? $"ffmpeg/ffprobe not found: photo verification and recovery are disabled. Install ffmpeg ({FfmpegTools.InstallCommand}) and restart."
            : $"ffmpeg: {Ffmpeg.Ffmpeg}");
    }

    public FfmpegTools? Ffmpeg { get; }
    public ObservableCollection<string> Sources { get; } = [];
    public ObservableCollection<PlanRow> Rows { get; } = [];
    public ObservableCollection<string> LogLines { get; } = [];
    public DataGridCollectionView RowsView { get; }
    public string TemplateHelp => "Tokens: " + string.Join(" ", LayoutTemplate.Tokens);

    [ObservableProperty] private string? _selectedSource;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))] private string _targetRoot = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomLayout), nameof(Template), nameof(LayoutPreview))]
    private LayoutOption _selectedLayout = LayoutOptions[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Template), nameof(LayoutPreview))]
    private string _customTemplate = LayoutTemplate.Default;

    [ObservableProperty] private bool _move;
    [ObservableProperty] private bool _fixExtensions = true;
    [ObservableProperty] private bool _skipDuplicates = true;
    [ObservableProperty] private bool _includeUnknown;
    [ObservableProperty] private bool _deepVerify = true;
    [ObservableProperty] private bool _verifyPhotos = true;
    [ObservableProperty] private int _recoveryRotation;
    [ObservableProperty] private string _status = "Drop folders to begin.";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressIndeterminate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(ExecuteCommand), nameof(UndoCommand), nameof(RecoverBrokenCommand), nameof(CancelCommand), nameof(SortCommand),
        nameof(FixExtensionsInPlaceCommand), nameof(SplitMixedCommand), nameof(ExtractHiddenJpegsCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteCommand), nameof(SortCommand))]
    private bool _planReady;

    public bool IsCustomLayout => SelectedLayout.IsCustom;
    public string Template => SelectedLayout.Template ?? CustomTemplate;

    public string LayoutPreview
    {
        get
        {
            if (LayoutTemplate.Validate(Template) is { } error)
                return error;
            var photo = Path.Combine("Gallery", LayoutTemplate.Expand(Template, PreviewDate, MediaKind.Photo, DateSource.Metadata, "JPEG"), "IMG_0001.jpg");
            var video = Path.Combine("Gallery", LayoutTemplate.Expand(Template, PreviewDate, MediaKind.Video, DateSource.Metadata, "MP4"), "VID_0002.mp4");
            return photo + "\n" + video;
        }
    }

    partial void OnSelectedLayoutChanged(LayoutOption value) => InvalidatePlan();
    partial void OnCustomTemplateChanged(string value) => InvalidatePlan();
    partial void OnMoveChanged(bool value) => InvalidatePlan();
    partial void OnFixExtensionsChanged(bool value) => InvalidatePlan();
    partial void OnSkipDuplicatesChanged(bool value) => InvalidatePlan();
    partial void OnIncludeUnknownChanged(bool value) => InvalidatePlan();
    partial void OnVerifyPhotosChanged(bool value) => InvalidatePlan();
    partial void OnDeepVerifyChanged(bool value) => InvalidatePlan();
    partial void OnTargetRootChanged(string value) => InvalidatePlan();

    public void ApplyCommandLine(string[] args)
    {
        var folders = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                TargetRoot = args[++i];
            else if (Directory.Exists(args[i]))
                folders.Add(args[i]);
        }
        if (folders.Count > 0)
            AddSources(folders);
    }

    [RelayCommand]
    private async Task AddSource()
    {
        var picked = await _folders.PickManyAsync("Select source folders");
        if (picked.Count == 0)
            return;
        AddNewSources(picked);
        InvalidatePlan();
        AnalyzeCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void RemoveSource()
    {
        if (SelectedSource is not null)
            Sources.Remove(SelectedSource);
        InvalidatePlan();
        AnalyzeCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task BrowseTarget()
    {
        if (await _folders.PickOneAsync("Select target folder") is { } folder)
            TargetRoot = folder;
    }

    [RelayCommand]
    private Task OpenTarget() => _folders.OpenAsync(TargetRoot);

    private bool CanAnalyze() => !IsBusy && Sources.Count > 0 && !string.IsNullOrWhiteSpace(TargetRoot);

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private Task Analyze() => RunBusy("Analyzing", async ct =>
    {
        if (LayoutTemplate.Validate(Template) is { } error)
        {
            Log(error);
            return;
        }
        if (IsInside(TargetRoot, Sources))
            Log("Note: the target is inside a source folder. Its Gallery/Broken/Recovered folders are skipped, anything else in it is scanned.");

        var options = BuildOptions();
        var progress = ProgressReporter();
        var planner = new Planner();
        var plan = await BuildPlanAsync(planner, options, progress, ct);

        Rows.Clear();
        foreach (var item in plan.Items)
            Rows.Add(new PlanRow(item, options.TargetRoot, _thumbnails) { IsKept = _keptInGallery.Contains(item.SourcePath) });
        _planner = planner;
        _plan = plan;
        PlanReady = plan.Items.Any(i => i.IsActionable);

        Summary = $"{plan.Count(PlanCategory.Gallery)} to gallery  ·  {plan.Count(PlanCategory.SetAside)} set aside  ·  {plan.Count(PlanCategory.Broken)} broken  ·  " +
                  $"{plan.Count(PlanAction.SkipDuplicate)} duplicates  ·  {plan.Count(PlanAction.SkipUnknown)} skipped  ·  " +
                  $"{plan.Count(Defect.WrongExtension)} wrong ext  ·  {plan.Count(Defect.Concatenated)} mixed  ·  " +
                  $"{plan.Count(Defect.HiddenJpeg)} hidden JPEGs  ·  {plan.Count(Defect.Filled) + plan.Count(Defect.Noise)} junk  ·  " +
                  $"{plan.ActionableBytes / 1024.0 / 1024.0:N0} MB";
        Log($"Plan: {Summary}");
        Status = "Review the plan, then press " + Verb + ".";
    });

    private bool CanExecute() => !IsBusy && PlanReady;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private Task Execute() => RunBusy(MovesFiles ? "Moving" : "Copying", async ct =>
    {
        var progress = ProgressReporter();
        var result = await RunPlanAsync(_plan!, progress, ct);
        foreach (var error in result.Errors)
            Log(error);
        Log($"Done: {result.Succeeded} ok, {result.Failed} failed. Undo journal: {result.JournalPath}");
        CompletedCount = result.Succeeded;
        Status = $"Done: {result.Succeeded} files {(MovesFiles ? "moved" : "copied")}.";
        PlanReady = false;
    });

    private bool CanUndo() => !IsBusy && !string.IsNullOrWhiteSpace(TargetRoot);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private Task Undo() => RunBusy("Undoing", async ct =>
    {
        var journal = Executor.LatestJournal(TargetRoot);
        if (journal is null)
        {
            Log("Nothing to undo in this target.");
            return;
        }
        var progress = ProgressReporter();
        var result = await Task.Run(() => Executor.UndoAsync(journal, progress, ct), ct);
        foreach (var error in result.Errors)
            Log(error);
        Log($"Undo: {result.Succeeded} reverted, {result.Failed} failed ({Path.GetFileName(journal)}).");
        InvalidatePlan();
    });

    private bool CanRecover() => !IsBusy && Ffmpeg is not null && Rows.Any(r => r.IsRecoverable);

    [RelayCommand(CanExecute = nameof(CanRecover))]
    private Task RecoverBroken() => RunBusy("Recovering", async ct =>
    {
        var outDir = Path.Combine(TargetRoot, Planner.RecoveredFolder);
        var targets = Rows.Where(r => r.IsRecoverable).ToList();
        var photos = targets.Where(r => r.Item.Media.Type.Kind == MediaKind.Photo).ToList();
        var videos = targets.Where(r => r.Item.Media.Type.Kind == MediaKind.Video).ToList();
        int done = 0, salvaged = 0;

        void Finished(PlanRow row, bool success, string message)
        {
            int n = Interlocked.Increment(ref done);
            if (success)
                Interlocked.Increment(ref salvaged);
            OnUi(() =>
            {
                row.Recovery = success ? message : "nothing: " + message;
                ProgressIndeterminate = false;
                ProgressValue = (double)n / targets.Count;
                Status = $"Recovering {n:N0} / {targets.Count:N0}";
            });
        }

        var photoRecovery = new PhotoRecovery(Ffmpeg!);
        await Task.Run(() => Parallel.ForEachAsync(photos, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2), CancellationToken = ct }, async (row, token) =>
        {
            try
            {
                var result = await photoRecovery.RecoverAsync(InputOf(row), Path.Combine(outDir, "Photos"), token);
                Finished(row, result.Success, result.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Finished(row, false, ex.Message);
            }
        }), ct);

        var videoRecovery = new VideoRecovery(Ffmpeg!);
        var videoLog = new Progress<string>(Log);
        var videoOptions = new RecoveryOptions { RotateClockwise = RecoveryRotation };
        foreach (var row in videos)
        {
            Log($"--- {row.FileName}");
            var input = InputOf(row);
            var output = Path.Combine(outDir, "Videos", Path.GetFileNameWithoutExtension(input) + "_recovered.mp4");
            try
            {
                var result = await Task.Run(() => videoRecovery.RecoverAsync(input, output, videoOptions, videoLog, ct), ct);
                Finished(row, result.Success, result.Success ? "video rebuilt" : result.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Finished(row, false, ex.Message);
                Log(ex.Message);
            }
        }

        Log($"Recovery: {salvaged:N0} of {targets.Count:N0} files gave something back. Output: {outDir}");
        Status = $"Recovery finished: {salvaged:N0} / {targets.Count:N0} salvaged. Output: {outDir}";
    });

    private bool CanFixExtensions() => !IsBusy && !IsImporting && _plan is not null && Rows.Any(r => r.Defect == Defect.WrongExtension);

    [RelayCommand(CanExecute = nameof(CanFixExtensions))]
    private Task FixExtensionsInPlace() => RunBusy("Renaming", async ct =>
    {
        var progress = ProgressReporter();
        var result = await Task.Run(() => Executor.FixExtensionsInPlaceAsync(_plan!, progress, ct), ct);
        foreach (var error in result.Errors)
            Log(error);
        Log($"Extensions fixed in place: {result.Succeeded} ok, {result.Failed} failed. Undo journal: {result.JournalPath}");
        Status = $"{result.Succeeded} extensions fixed. Analyze again to refresh the plan.";
        InvalidatePlan();
    });

    private bool CanSplitMixed() => !IsBusy && Rows.Any(r => r.Defect == Defect.Concatenated);

    [RelayCommand(CanExecute = nameof(CanSplitMixed))]
    private Task SplitMixed() => RunSalvage("Splitting", r => r.Defect == Defect.Concatenated, "Mixed", async (row, outDir, ct) =>
    {
        var split = await ConcatenationSplitter.SplitAsync(row.Item.Media, outDir, ct);
        return $"split: {Path.GetFileName(split.Media)} + {Path.GetFileName(split.Remainder)}";
    });

    private bool CanExtractHidden() => !IsBusy && Rows.Any(r => r.Item.Media.EmbeddedJpegs > 0);

    [RelayCommand(CanExecute = nameof(CanExtractHidden))]
    private Task ExtractHiddenJpegs() => RunSalvage("Extracting", r => r.Item.Media.EmbeddedJpegs > 0, "Hidden JPEGs", async (row, outDir, ct) =>
    {
        var outputs = await EmbeddedJpeg.ExtractAsync(row.SourcePath, outDir, ct);
        return $"{outputs.Count} JPEG(s) extracted";
    });

    private Task RunSalvage(string stage, Func<PlanRow, bool> applies, string folder, Func<PlanRow, string, CancellationToken, Task<string>> salvage) =>
        RunBusy(stage, async ct =>
        {
            var outDir = Path.Combine(TargetRoot, Planner.RecoveredFolder, folder);
            var targets = Rows.Where(applies).ToList();
            for (int i = 0; i < targets.Count; i++)
            {
                var row = targets[i];
                Status = $"{stage} {i + 1:N0} / {targets.Count:N0}";
                ProgressIndeterminate = false;
                ProgressValue = (double)(i + 1) / targets.Count;
                try
                {
                    row.Recovery = await Task.Run(() => salvage(row, outDir, ct), ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    row.Recovery = "failed: " + ex.Message;
                    Log($"{row.FileName}: {ex.Message}");
                }
            }
            Log($"{stage}: {targets.Count:N0} files processed. Output: {outDir}");
            Status = $"{stage} finished. Output: {outDir}";
        });

    private static string InputOf(PlanRow row) => File.Exists(row.Item.Destination) ? row.Item.Destination! : row.SourcePath;

    private bool CanCancel() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    private SortOptions BuildOptions() => IsImporting ? Importer.CopyOnly(ChosenOptions()) : ChosenOptions();

    private SortOptions ChosenOptions() => new()
    {
        Sources = Sources.ToList(),
        TargetRoot = TargetRoot,
        Template = Template,
        Naming = Naming,
        Move = Move,
        FixExtensions = FixExtensions,
        SkipDuplicates = SkipDuplicates,
        IncludeUnknown = IncludeUnknown,
        DeepVerifyVideos = DeepVerify && Ffmpeg is not null,
        VerifyPhotosByDecoding = VerifyPhotos && Ffmpeg is not null,
        DetectClutter = true,
        SetAside = _setAsideKinds.ToHashSet(),
        KeepInGallery = _keptInGallery.ToHashSet(PathRules.Comparer),
        FfmpegDirectory = Ffmpeg is null ? null : Path.GetDirectoryName(Ffmpeg.Ffmpeg)
    };

    private async Task RunBusy(string stage, Func<CancellationToken, Task> work)
    {
        _cts = new CancellationTokenSource();
        IsBusy = true;
        ProgressIndeterminate = true;
        Status = stage + "...";
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
            Log($"{stage} cancelled.");
        }
        catch (Exception ex)
        {
            Status = "Error: " + ex.Message;
            Log(ex.ToString());
            CrashLog.Write(ex);
        }
        finally
        {
            IsBusy = false;
            ProgressIndeterminate = false;
            ProgressValue = 0;
            _cts.Dispose();
            _cts = null;
            RecoverBrokenCommand.NotifyCanExecuteChanged();
            FixExtensionsInPlaceCommand.NotifyCanExecuteChanged();
            SplitMixedCommand.NotifyCanExecuteChanged();
            ExtractHiddenJpegsCommand.NotifyCanExecuteChanged();
        }
    }

    private IProgress<ProgressInfo> ProgressReporter() => new Progress<ProgressInfo>(p =>
    {
        ProgressIndeterminate = p.Total == 0;
        ProgressValue = p.Fraction;
        Status = p.Total > 0 ? $"{p.Stage} {p.Done:N0} / {p.Total:N0}" : p.Stage + "...";
    });

    private void InvalidatePlan()
    {
        if (_plan is null)
            return;
        _plan = null;
        PlanReady = false;
        Status = "Settings changed: analyze again.";
    }

    private static bool IsInside(string target, IEnumerable<string> sources)
    {
        if (string.IsNullOrWhiteSpace(target))
            return false;
        var t = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)) + Path.DirectorySeparatorChar;
        return sources.Any(s => t.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(s)) + Path.DirectorySeparatorChar, PathRules.Comparison));
    }

    public void ReportCrash(Exception error, string logPath)
    {
        Status = $"{error.Message} The operation was stopped; the app keeps running.";
        Log($"Error: {error.Message} Details: {logPath}");
        IsLogOpen = true;
    }

    private void AddNewSources(IEnumerable<string> folders)
    {
        foreach (var folder in folders.Where(f => !Sources.Contains(f, PathRules.Comparer)))
            Sources.Add(folder);
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private void Log(string message) => OnUi(() =>
    {
        LogLines.Add($"{DateTime.Now:HH:mm:ss}  {message}");
        if (LogLines.Count > 2000)
            LogLines.RemoveAt(0);
    });
}
