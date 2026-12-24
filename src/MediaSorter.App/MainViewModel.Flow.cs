using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    private bool _countsQueued;
    private bool _checking;

    public IReadOnlyList<ResultCategory> Categories { get; private set; } = [];
    public IReadOnlyList<ResultCategory> Problems { get; private set; } = [];
    public InboxViewModel Inbox { get; }
    public bool HasFfmpeg => Ffmpeg is not null;
    public string FfmpegNote => HasFfmpeg
        ? "ffmpeg found: deep checks and recovery available"
        : $"ffmpeg not found: deep checks and recovery are off ({FfmpegTools.InstallCommand})";
    public bool HasSources => Sources.Count > 0;
    public bool HasResults => Rows.Count > 0;

    [ObservableProperty] private AppScreen _screen;
    [ObservableProperty] private bool _isSettingsOpen;
    [ObservableProperty] private bool _isDetailsOpen;
    [ObservableProperty] private ResultCategory? _selectedCategory;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _isLogOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DoneHeadline))]
    private int _completedCount;

    private int ReadyCount => Rows.Count(r => r.Item.IsActionable && r.Item.Category == PlanCategory.Gallery);
    private int ActionableCount => Rows.Count(r => r.Item.IsActionable);
    private int ProblemCount => Rows.Count(r => r.Tone is not ("ok" or "apart"));
    private string Verb => MovesFiles ? "Move" : "Copy";
    private string TargetName => Path.GetFileName(Path.TrimEndingDirectorySeparator(TargetRoot)) is { Length: > 0 } name ? name : TargetRoot;

    public string Headline => _importScan is { } scan && IsImporting ? $"{Count(scan.Found, "file", "files")} on {ImportDevice!.Name}" : $"{Rows.Count:N0} files checked";
    public string ReadyText => ReadyCount switch
    {
        0 when IsImporting => "Nothing new to import.",
        1 when IsImporting => "1 photo or video is new and ready to import.",
        var n when IsImporting => $"{n:N0} photos and videos are new and ready to import.",
        0 => "No healthy photos or videos were found.",
        1 => "1 photo or video is fine and ready to sort by date.",
        var n => $"{n:N0} photos and videos are fine and ready to sort by date."
    };
    public string ProblemText => ProblemCount == 0
        ? Skips.HasAny ? "No damaged files found, but some steps were skipped. The reasons are below." : "No problems found."
        : $"{ProblemCount:N0} need a look. Each group below says what is wrong and what can be done.";
    public string ExecuteLabel => IsImporting && ActionableCount == 0 ? "Nothing to import" : $"{Verb} {Count(ActionableCount, "file", "files")} to “{TargetName}”";
    public string DoneHeadline => $"Done. {Count(CompletedCount, "file", "files")} {(MovesFiles ? "moved" : "copied")}.";

    partial void OnSelectedCategoryChanged(ResultCategory? value) => RowsView.Refresh();
    partial void OnSearchChanged(string value) => RowsView.Refresh();

    private void WireFlow()
    {
        WireSetAside();
        Categories =
        [
            new("All files", "Everything that was checked.", "Fg", _ => true) { IsProblem = false },
            new("Healthy", "Sorted into Gallery by date.", "Good", r => r.Item.IsActionable && r.Item.Category == PlanCategory.Gallery) { IsProblem = false },
            .. SetAsideGroups,
            new("Damaged", "The file is corrupt. Recovery keeps what still works: the preview image or the playable part.", "Danger",
                r => r.IsBroken && r.Defect is Defect.None or Defect.Corrupt) { FixLabel = "Try to recover", Fix = RecoverBrokenCommand },
            new("Wrong extension", "Fine files with a misleading name, like a video called .jpg. Sorted copies get the right name.", "Info",
                r => r.Defect == Defect.WrongExtension) { FixLabel = "Rename originals too", Fix = FixExtensionsInPlaceCommand },
            new("Two files stuck together", "A good file with another file's data glued to its end.", "Warn",
                r => r.Defect == Defect.Concatenated) { FixLabel = "Split them", Fix = SplitMixedCommand },
            new("Hidden photos", "Unreadable data that still has intact photos inside.", "Purple",
                r => r.Defect == Defect.HiddenJpeg || r.Item.Media.EmbeddedJpegs > 0) { FixLabel = "Pull out the photos", Fix = ExtractHiddenJpegsCommand },
            new("Empty or noise", "Only zeros or random data. There is nothing to save.", "MutedTone", r => r.Item.Category == PlanCategory.Junk),
            new("Duplicates", "Exact copies of another file. Only one is kept.", "MutedTone", r => r.Item.Action == PlanAction.SkipDuplicate),
            new("Not media", "Not a photo or video, so it is left alone.", "MutedTone", r => r.Item is { Action: PlanAction.SkipUnknown, IsUnrecognisedMedia: false }),
            new("Skipped", "Could not be read, or in a format MediaSorter doesn't know. The reasons are on the summary.", "Danger", IsSkipped) { IsProblem = false }
        ];
        Problems = Categories.Where(c => c.IsProblem).ToList();
        SelectedCategory = Categories[0];

        Sources.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSources));
            OnPropertyChanged(nameof(CanLookForDuplicates));
            OnPropertyChanged(nameof(LookForFacesLabel));
            AnalyzeCommand.NotifyCanExecuteChanged();
        };
        Rows.CollectionChanged += OnRowsChanged;
        PropertyChanged += OnOwnPropertyChanged;
    }

    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TargetRoot) or nameof(Move):
                OnPropertyChanged(nameof(ExecuteLabel));
                break;
            case nameof(IsBusy) when !IsBusy:
                Dispatcher.UIThread.Post(RefreshPlan, DispatcherPriority.Background);
                break;
        }
    }

    private void RefreshPlan()
    {
        ApplyNamesAndCities();
        RecheckIfStale();
    }

    private void RecheckIfStale()
    {
        if (!IsBusy && !_checking && !IsSettingsOpen && _plan is null && (HasResults || IsImporting) && Screen == AppScreen.Review && Status != "Cancelled.")
            _ = CheckAsync();
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueCounts();

    private void QueueCounts()
    {
        if (_countsQueued)
            return;
        _countsQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _countsQueued = false;
            foreach (var category in Categories)
                category.Count = Rows.Count(category.Matches);
            foreach (var name in new[] { nameof(HasResults), nameof(Headline), nameof(ReadyText), nameof(ProblemText), nameof(ExecuteLabel), nameof(HasSetAsideGroups), nameof(IsNamingByDate), nameof(NamingNote), nameof(IsSortingByCity), nameof(CityNote) })
                OnPropertyChanged(name);
        }, DispatcherPriority.Background);
    }

    private static bool IsSkipped(PlanRow row) => row.Item.Action == PlanAction.SkipError || row.Item.IsUnrecognisedMedia;

    private bool IsVisible(PlanRow row) =>
        (SelectedCategory?.Matches(row) ?? true) && (string.IsNullOrWhiteSpace(Search) || row.Contains(Search.Trim()));

    public void AddSources(IEnumerable<string> paths)
    {
        EndImport();
        Skips.Clear();
        AddNewSources(paths.Select(p => Directory.Exists(p) ? p : Path.GetDirectoryName(p)).OfType<string>().Where(Directory.Exists));
        if (!HasSources)
            return;
        if (string.IsNullOrWhiteSpace(TargetRoot))
            TargetRoot = DefaultTarget(Sources[0]);
        InvalidatePlan();
        _ = CheckAsync();
    }

    private static string DefaultTarget(string source)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var parent = Path.GetDirectoryName(full);
        return parent is null ? Path.Combine(full, "Sorted") : Path.Combine(parent, Path.GetFileName(full) + " (sorted)");
    }

    private async Task CheckAsync()
    {
        if (_checking || !AnalyzeCommand.CanExecute(null))
            return;
        _checking = true;
        IsDetailsOpen = false;
        DescribeCheck();
        Screen = AppScreen.Working;
        try
        {
            await AnalyzeCommand.ExecuteAsync(null);
        }
        finally
        {
            _checking = false;
            Screen = HasResults || IsImporting && _importScan is not null ? AppScreen.Review : AppScreen.Start;
        }
    }

    [RelayCommand]
    private async Task ChooseFolders()
    {
        var picked = await _folders.PickManyAsync("Choose photo and video folders");
        if (picked.Count > 0)
            AddSources(picked);
    }

    [RelayCommand]
    private void RemoveFolder(string path)
    {
        Sources.Remove(path);
        InvalidatePlan();
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task Sort()
    {
        CompletedCount = 0;
        await ExecuteCommand.ExecuteAsync(null);
        if (CompletedCount > 0)
            Screen = AppScreen.Done;
    }

    [RelayCommand]
    private async Task UndoRun()
    {
        bool fromDuplicates = Screen == AppScreen.Duplicates;
        if (Screen == AppScreen.Done)
            Screen = AppScreen.Review;
        await UndoCommand.ExecuteAsync(null);
        if (fromDuplicates)
            LeaveDuplicates();
    }

    [RelayCommand]
    private void StartOver()
    {
        if (IsBusy)
            return;
        EndImport();
        Sources.Clear();
        Rows.Clear();
        _keptInGallery.Clear();
        Skips.Clear();
        TargetRoot = "";
        Summary = "";
        IsDetailsOpen = false;
        IsSettingsOpen = false;
        Screen = AppScreen.Start;
        Status = "Drop folders to begin.";
    }

    [RelayCommand]
    private void ShowFiles(ResultCategory? category)
    {
        SelectedCategory = category ?? Categories[0];
        IsDetailsOpen = true;
    }

    [RelayCommand]
    private void HideFiles() => IsDetailsOpen = false;

    [RelayCommand]
    private void OpenSettings() => IsSettingsOpen = true;

    [RelayCommand]
    private void CloseSettings()
    {
        IsSettingsOpen = false;
        ApplyNamesAndCities();
        if (HasSources && _plan is null)
            _ = CheckAsync();
    }

    [RelayCommand]
    private void ToggleLog() => IsLogOpen = !IsLogOpen;
}
