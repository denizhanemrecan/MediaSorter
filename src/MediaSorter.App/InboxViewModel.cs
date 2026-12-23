using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;

namespace MediaSorter.App;

public sealed partial class InboxViewModel : ObservableObject
{
    private const string GalleryFolderName = "Gallery";

    private readonly IInboxSchedule _schedule;
    private readonly IFolderAccess _folders;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _waitingFiles = "";
    [ObservableProperty] private bool _namesByDate;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Preview))] private bool _cityFolders;
    [ObservableProperty] private bool _setsClutterAside;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolders), nameof(CanSort))]
    [NotifyCanExecuteChangedFor(nameof(SortNowCommand))]
    private string _inbox = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolders), nameof(CanSort), nameof(Preview))]
    [NotifyCanExecuteChangedFor(nameof(SortNowCommand), nameof(UndoCommand), nameof(OpenGalleryCommand))]
    private string _targetRoot = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortsAutomatically))]
    private bool _isEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSort))]
    [NotifyCanExecuteChangedFor(nameof(SortNowCommand), nameof(UndoCommand), nameof(BrowseInboxCommand), nameof(BrowseTargetCommand))]
    private bool _isWorking;

    public InboxViewModel(IInboxSchedule schedule, IFolderAccess folders, SkipsViewModel skips)
    {
        Skips = skips;
        _schedule = schedule;
        _folders = folders;
        var settings = InboxSettings.Load();
        _inbox = settings.Inbox;
        _targetRoot = settings.TargetRoot;
        _isEnabled = settings.Enabled;
        _namesByDate = settings.NamesByDate;
        _cityFolders = settings.CityFolders;
        _setsClutterAside = settings.SetsClutterAside;
    }

    public SkipsViewModel Skips { get; }
    public bool HasFolders => Inbox.Length > 0 && TargetRoot.Length > 0;
    public string ToggleHint => $"Looks every {_schedule.Interval.TotalMinutes:0} minutes, then closes.{(_schedule.PausesOnBattery ? " Pauses on battery." : "")}";
    public string Preview => Path.Combine(TargetRoot, GalleryFolderName, "Photos", "2026", "12 December", CityFolders ? "Istanbul" : "");

    public bool SortsAutomatically
    {
        get => IsEnabled;
        set
        {
            if (value != IsEnabled)
                _ = WorkAsync("", () => SetEnabledAsync(value));
        }
    }

    private InboxSettings Settings => new() { Inbox = Inbox, TargetRoot = TargetRoot, Enabled = IsEnabled, NamesByDate = NamesByDate, CityFolders = CityFolders, SetsClutterAside = SetsClutterAside };
    private InboxJob Job => Settings.Job;
    private bool IsIdle => !IsWorking;
    public bool CanSort => IsIdle && HasFolders;
    private bool HasTarget => IsIdle && TargetRoot.Length > 0;

    [RelayCommand]
    private async Task Open()
    {
        IsOpen = true;
        ShowLastReport();
        await CountWaitingFilesAsync();
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task BrowseInbox()
    {
        if (await _folders.PickOneAsync("Choose the folder your phone sends files to") is { } folder)
            await ChangeFoldersAsync(folder, TargetRoot);
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task BrowseTarget()
    {
        if (await _folders.PickOneAsync("Choose where the Gallery is, or should be created") is { } folder)
            await ChangeFoldersAsync(Inbox, WithoutGalleryFolder(folder));
    }

    [RelayCommand(CanExecute = nameof(CanSort))]
    private Task SortNow() => WorkAsync("Sorting…", async () =>
    {
        var job = Job;
        var result = await Task.Run(() => InboxSorter.RunAsync(job, InboxSorter.InteractiveSettle, waitForSettle: true, maxParallelism: 2, progress: null, CancellationToken.None));
        InboxSettings.Save(new InboxReport(DateTime.Now, result));
        ShowLastReport();
    });

    [RelayCommand(CanExecute = nameof(HasTarget))]
    private Task Undo() => WorkAsync("Undoing…", async () =>
    {
        if (Executor.LatestJournal(TargetRoot, inbox: true) is not { } journal)
        {
            Message = "Nothing to undo.";
            return;
        }
        var result = await Task.Run(() => Executor.UndoAsync(journal, progress: null, CancellationToken.None));
        Message = $"{result.Succeeded:N0} files put back in the inbox. They will stay there."
                  + (result.Failed > 0 ? $"\n{result.Failed:N0} could not be put back, reasons below." : "");
        Skips.Show(SkipSource.Working, result.Skipped);
    });

    [RelayCommand(CanExecute = nameof(HasTarget))]
    private Task OpenGallery()
    {
        var gallery = Path.Combine(TargetRoot, GalleryFolderName);
        return _folders.OpenAsync(Directory.Exists(gallery) ? gallery : TargetRoot);
    }

    private async Task ChangeFoldersAsync(string inbox, string targetRoot)
    {
        Inbox = inbox;
        TargetRoot = targetRoot;
        Message = "";
        await WorkAsync("", async () =>
        {
            if (IsEnabled)
                await SetEnabledAsync(false);
            Save();
            if (HasFolders && Job.Validate() is { } problem)
                Message = problem;
        });
    }

    private async Task SetEnabledAsync(bool enabled)
    {
        if (enabled && Job.Validate() is { } problem)
        {
            Message = problem;
            return;
        }
        if (enabled)
            await _schedule.RegisterAsync();
        else
            await _schedule.RemoveAsync();
        IsEnabled = enabled;
        Save();
        Message = enabled ? "On. The first look is in about a minute." : "Off.";
    }

    private void Save() => Settings.Save();

    partial void OnNamesByDateChanged(bool value) => Save();
    partial void OnCityFoldersChanged(bool value) => Save();
    partial void OnSetsClutterAsideChanged(bool value) => Save();

    private async Task WorkAsync(string startMessage, Func<Task> work)
    {
        IsWorking = true;
        Message = startMessage;
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Message = ex.Message;
            CrashLog.Write(ex);
        }
        finally
        {
            IsWorking = false;
            OnPropertyChanged(nameof(SortsAutomatically));
        }
        await CountWaitingFilesAsync();
    }

    private async Task CountWaitingFilesAsync()
    {
        var inbox = Inbox;
        if (!HasFolders || Job.Validate() is not null)
        {
            WaitingFiles = "";
            return;
        }
        int count = await Task.Run(() => InboxSorter.CountFiles(inbox, CancellationToken.None));
        WaitingFiles = count == 0 ? "The inbox is empty." : $"{count:N0} files are in the inbox now. Photos and videos among them will be moved.";
    }

    private void ShowLastReport()
    {
        if (InboxSettings.LastReport() is not { } report)
            return;
        var result = report.Result;
        var parts = new List<string> { result.Problem ?? $"{result.Sorted:N0} sorted" };
        if (result.SetAside > 0) parts.Add($"{result.SetAside:N0} screenshots or WhatsApp files, moved to Set aside");
        if (result.Duplicates > 0) parts.Add($"{result.Duplicates:N0} already in the Gallery, set aside in Duplicates");
        if (result.Broken > 0) parts.Add($"{result.Broken:N0} damaged, moved to Broken");
        if (result.Damaged > 0) parts.Add($"{result.Damaged:N0} look damaged and wait a day in the inbox");
        if (result.Waiting > 0) parts.Add($"{result.Waiting:N0} still arriving");
        if (result.LeftAlone > 0) parts.Add($"{result.LeftAlone:N0} left alone");
        Skips.Show(SkipSource.Working, result.Skipped ?? []);
        Message = $"Last look {report.At:d MMM HH:mm}\n" + string.Join("\n", parts);
    }

    internal static string WithoutGalleryFolder(string folder) =>
        Path.GetFileName(folder).Equals(GalleryFolderName, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(folder) is { } parent ? parent : folder;
}
