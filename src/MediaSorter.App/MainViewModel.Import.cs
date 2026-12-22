using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Import;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    private const string CheckingTitle = "Checking your files…";
    private const string CheckingHint = "Photos and videos are opened one by one to find damaged ones.";

    private readonly Func<IReadOnlyList<ImportDevice>> _findDevices;
    private ImportScan? _importScan;
    private LayoutOption? _layoutBeforeImport;
    private bool _includesRemoved;
    private bool _lookingForDevices;

    public ObservableCollection<ImportDevice> Devices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImporting), nameof(CanLookForDuplicates))]
    private ImportDevice? _importDevice;

    public bool IsImporting => ImportDevice is not null;
    public bool CanLookForDuplicates => HasSources && !IsImporting;
    public bool HasRemovedEarlier => IsImporting && !_includesRemoved && _importScan is { RemovedEarlier: > 0 };
    public string ImportNote => _importScan is { } scan && IsImporting
        ? $"{Count(scan.InGallery, "file is", "files are")} already in your Gallery and will be skipped. Nothing on the device is changed."
        : "";
    public string RemovedNote => _importScan is { } scan
        ? $"{Count(scan.RemovedEarlier, "file was", "files were")} imported before but {(scan.RemovedEarlier == 1 ? "is" : "are")} no longer in your Gallery."
        : "";
    public string DoneDetail => IsImporting
        ? "The new files are in Gallery, sorted by date. Every copy was checked, and the originals are still on the device."
        : "Healthy files are in Gallery, sorted by date. Damaged ones are kept apart in Broken.";

    private bool MovesFiles => Move && !IsImporting;

    public async Task LookForDevicesAsync()
    {
        if (_lookingForDevices || IsBusy || Screen != AppScreen.Start)
            return;
        _lookingForDevices = true;
        try
        {
            var found = await Task.Run(_findDevices);
            if (found.SequenceEqual(Devices))
                return;
            Devices.Clear();
            foreach (var device in found)
                Devices.Add(device);
        }
        finally
        {
            _lookingForDevices = false;
        }
    }

    [RelayCommand]
    private async Task ImportFrom(ImportDevice device)
    {
        if (IsBusy)
            return;
        var target = RememberedGallery();
        if (target is null)
        {
            if (await _folders.PickOneAsync("Choose where the Gallery is, or should be created") is not { } picked)
                return;
            target = InboxViewModel.WithoutGalleryFolder(picked);
        }
        await ImportAsync(device, target);
    }

    [RelayCommand]
    private async Task ImportFromFolder()
    {
        if (await _folders.PickOneAsync("Choose a card or folder to import from") is { } folder)
            await ImportFrom(ImportDevice.At(folder));
    }

    public async Task ImportAsync(ImportDevice device, string targetRoot)
    {
        EndImport();
        Sources.Clear();
        Rows.Clear();
        _keptInGallery.Clear();
        Skips.Clear();
        ImportDevice = device;
        TargetRoot = targetRoot;
        if (Importer.Refusal(device.Root, BuildOptions()) is { } refusal)
        {
            EndImport();
            TargetRoot = "";
            Status = refusal;
            return;
        }
        _layoutBeforeImport = SelectedLayout;
        SelectedLayout = LayoutOptions.Single(l => l.Template == LayoutTemplate.KindFirst);
        Sources.Add(device.Root);
        await CheckAsync();
    }

    [RelayCommand]
    private Task IncludeRemoved()
    {
        _includesRemoved = true;
        return CheckAsync();
    }

    private void EndImport()
    {
        if (!IsImporting)
            return;
        ImportDevice = null;
        _importScan = null;
        _includesRemoved = false;
        if (_layoutBeforeImport is { } layout)
            SelectedLayout = layout;
        _layoutBeforeImport = null;
        Sources.Clear();
        TargetRoot = "";
        OnImportChanged();
    }

    private async Task<SortPlan> BuildPlanAsync(Planner planner, SortOptions options, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        if (!IsImporting)
            return await Task.Run(() => planner.BuildAsync(options, progress, ct), ct);

        _importScan = null;
        bool includeRemoved = _includesRemoved;
        var scan = await Task.Run(() => Importer.ScanAsync(planner, options, includeRemoved, progress, ct), ct);
        _importScan = scan;
        OnImportChanged();
        return scan.Plan;
    }

    private async Task<ExecutionResult> RunPlanAsync(SortPlan plan, IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        if (!IsImporting)
            return await Task.Run(() => Executor.ExecuteAsync(plan, progress, ct), ct);

        new ImportSettings(plan.Options.TargetRoot).Save();
        return await Task.Run(() => Importer.RunAsync(plan, progress, ct), ct);
    }

    private void OnImportChanged()
    {
        foreach (var name in new[] { nameof(ImportNote), nameof(RemovedNote), nameof(HasRemovedEarlier), nameof(DoneDetail) })
            OnPropertyChanged(name);
        QueueCounts();
    }

    private void DescribeCheck()
    {
        WorkingTitle = IsImporting ? $"Looking for new files on {ImportDevice!.Name}…" : CheckingTitle;
        WorkingHint = IsImporting ? "They are compared with your Gallery. The first time can take a few minutes." : CheckingHint;
    }

    private static string? RememberedGallery() =>
        new[] { ImportSettings.Load()?.TargetRoot, InboxSettings.Load().TargetRoot }.FirstOrDefault(Directory.Exists);

    private static string Count(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";
}
