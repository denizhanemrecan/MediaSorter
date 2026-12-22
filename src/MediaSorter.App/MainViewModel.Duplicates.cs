using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Duplicates;
using Microsoft.Win32;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    public ObservableCollection<DuplicateGroupView> ExactGroups { get; } = [];
    public ObservableCollection<DuplicateGroupView> SimilarGroups { get; } = [];
    public ObservableCollection<DuplicateGroupView> SamePixelsGroups { get; } = [];

    [ObservableProperty] private string _workingTitle = "Checking your files…";
    [ObservableProperty] private string _workingHint = "Photos and videos are opened one by one to find damaged ones.";
    [ObservableProperty] private string _duplicatesHeadline = "";
    [ObservableProperty] private string _duplicatesDetail = "";
    [ObservableProperty] private string _similarNote = "";
    [ObservableProperty] private bool _showExactSets;

    private int ExactExtraCount => ExactGroups.Sum(g => g.Tiles.Count - 1);
    private long ExactExtraBytes => ExactGroups.Sum(g => g.Tiles.Skip(1).Sum(t => t.File.Size));
    public bool HasExactExtras => ExactExtraCount > 0;
    public bool HasSimilar => SimilarGroups.Count > 0;
    public int SelectedSimilarCount => SimilarGroups.Sum(g => g.SelectedCount);
    public bool HasSimilarSelection => SelectedSimilarCount > 0;
    public bool HasSamePixels => SamePixelsGroups.Count > 0;
    public int SelectedSamePixelsCount => SamePixelsGroups.Sum(g => g.SelectedCount);
    public bool HasSamePixelsSelection => SelectedSamePixelsCount > 0;
    public string SamePixelsLabel => SelectedSamePixelsCount switch
    {
        0 => "Tick the photos you want to set aside",
        1 => "Set aside 1 photo",
        var n => $"Set aside {n:N0} photos"
    };
    public string ExactLabel => ExactExtraCount == 1
        ? $"Set aside the identical copy ({DuplicateTile.FormatSize(ExactExtraBytes)})"
        : $"Set aside {ExactExtraCount:N0} identical copies ({DuplicateTile.FormatSize(ExactExtraBytes)})";
    public string SimilarLabel => SelectedSimilarCount switch
    {
        0 => "Tick the photos you want to set aside",
        1 => "Set aside 1 selected photo",
        var n => $"Set aside {n:N0} selected photos"
    };

    private void OnDuplicatesChanged()
    {
        foreach (var name in new[] { nameof(HasExactExtras), nameof(HasSimilar), nameof(SelectedSimilarCount), nameof(HasSimilarSelection), nameof(ExactLabel), nameof(SimilarLabel), nameof(HasSamePixels), nameof(SelectedSamePixelsCount), nameof(HasSamePixelsSelection), nameof(SamePixelsLabel) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void ToggleExactSets() => ShowExactSets = !ShowExactSets;

    [RelayCommand]
    private async Task ChooseFoldersForDuplicates()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Choose folders to search for duplicates" };
        if (dialog.ShowDialog() != true)
            return;
        foreach (var folder in dialog.FolderNames.Where(f => !Sources.Contains(f, StringComparer.OrdinalIgnoreCase)))
            Sources.Add(folder);
        await FindDuplicates();
    }

    [RelayCommand]
    private async Task FindDuplicates()
    {
        if (IsBusy || !HasSources)
            return;
        if (string.IsNullOrWhiteSpace(TargetRoot))
            TargetRoot = DefaultTarget(Sources[0]);

        var previous = Screen == AppScreen.Duplicates ? (HasResults ? AppScreen.Review : AppScreen.Start) : Screen;
        WorkingTitle = "Looking for duplicates…";
        WorkingHint = "Identical copies are found quickly. Comparing photos by eye takes a few minutes on a big folder.";
        IsDetailsOpen = false;
        Screen = AppScreen.Working;
        DuplicateReport? report = null;

        await RunBusy("Finding duplicates", async ct =>
        {
            var options = new DuplicateOptions
            {
                Sources = Sources.ToList(),
                TargetRoot = TargetRoot,
                FfmpegDirectory = Ffmpeg is null ? null : Path.GetDirectoryName(Ffmpeg.Ffmpeg)
            };
            var progress = ProgressReporter();
            report = await Task.Run(() => DuplicateFinder.FindAsync(options, progress, ct), ct);
            Status = $"{report.FilesScanned:N0} files compared.";
            Log($"Duplicates: {report.Exact.Count} identical groups, {report.Similar.Count} similar groups, {report.FilesScanned} files scanned.");
        });

        WorkingTitle = "Checking your files…";
        WorkingHint = "Photos and videos are opened one by one to find damaged ones.";
        if (report is null)
        {
            Screen = previous;
            return;
        }
        ShowDuplicates(report);
        Screen = AppScreen.Duplicates;
    }

    private void ShowDuplicates(DuplicateReport report)
    {
        ExactGroups.Clear();
        SimilarGroups.Clear();
        SamePixelsGroups.Clear();
        foreach (var group in report.SamePixels)
        {
            var view = new DuplicateGroupView(group, OnDuplicatesChanged);
            foreach (var tile in view.Tiles.Skip(1))
                tile.IsSelected = true;
            SamePixelsGroups.Add(view);
        }
        foreach (var group in report.Exact)
            ExactGroups.Add(new DuplicateGroupView(group, OnDuplicatesChanged));
        foreach (var group in report.Similar)
            SimilarGroups.Add(new DuplicateGroupView(group, OnDuplicatesChanged));

        DuplicatesHeadline = ExactExtraCount switch
        {
            0 => "No identical copies found",
            1 => "1 identical copy found",
            var n => $"{n:N0} identical copies found"
        };
        DuplicatesDetail = ExactExtraCount == 0
            ? $"{report.FilesScanned:N0} files compared."
            : $"{report.FilesScanned:N0} files compared. One file of each set stays where it is; the copies go to the Duplicates folder and Undo puts them back.";
        SimilarNote = report.SimilarSkippedReason is { } reason
            ? $"Look-alike photos were not compared: {reason}."
            : report.Similar.Count == 0
                ? "No look-alike photos found."
                : "These look alike, but some may be edits or other versions you want to keep. Nothing is ticked: choose which one to keep and tick the ones to set aside.";
        OnDuplicatesChanged();
    }

    [RelayCommand]
    private Task SetAsideExact() =>
        MoveDuplicates(ExactGroups.SelectMany(g => g.Tiles.Skip(1).Select(t => (Tile: t, Move: new DuplicateMove(t.File, g.Keep.File)))).ToList(), ExactGroups);

    [RelayCommand]
    private Task SetAsideSamePixels() =>
        MoveDuplicates(SamePixelsGroups.SelectMany(g => g.Tiles.Where(t => t.IsSelected && t != g.Keep).Select(t => (Tile: t, Move: new DuplicateMove(t.File, g.Keep.File)))).ToList(), SamePixelsGroups);

    [RelayCommand]
    private Task SetAsideSimilar() =>
        MoveDuplicates(SimilarGroups.SelectMany(g => g.Tiles.Where(t => t.IsSelected && t != g.Keep).Select(t => (Tile: t, Move: new DuplicateMove(t.File, g.Keep.File)))).ToList(), SimilarGroups);

    private async Task MoveDuplicates(List<(DuplicateTile Tile, DuplicateMove Move)> picked, ObservableCollection<DuplicateGroupView> groups)
    {
        if (IsBusy || picked.Count == 0)
            return;
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await RunBusy("Setting aside", async ct =>
        {
            var progress = ProgressReporter();
            var result = await Task.Run(() => DuplicateMover.MoveAsync(picked.Select(p => p.Move).ToList(), TargetRoot, progress, ct), ct);
            foreach (var error in result.Errors)
                Log(error);
            failed.UnionWith(picked.Select(p => p.Move.File.Path).Where(path => File.Exists(path)));
            Status = $"{(result.Succeeded == 1 ? "1 file" : $"{result.Succeeded:N0} files")} moved to Duplicates{(result.Failed > 0 ? $", {result.Failed:N0} skipped (see log)" : "")}. Undo puts them back.";
        });

        var moved = picked.Where(p => !failed.Contains(p.Move.File.Path)).Select(p => p.Tile).ToHashSet();
        foreach (var group in groups.ToList())
        {
            group.Remove(moved);
            if (group.Tiles.Count < 2)
                groups.Remove(group);
        }
        if (groups == ExactGroups && moved.Count > 0)
        {
            DuplicatesHeadline = ExactExtraCount == 0 ? "Identical copies set aside" : $"{ExactExtraCount:N0} identical copies left";
            DuplicatesDetail = $"{moved.Count:N0} moved to the Duplicates folder in {TargetRoot}. Undo last run puts them back.";
        }
        OnDuplicatesChanged();
    }

    [RelayCommand]
    private void LeaveDuplicates()
    {
        ExactGroups.Clear();
        SimilarGroups.Clear();
        SamePixelsGroups.Clear();
        OnDuplicatesChanged();
        Screen = HasResults ? AppScreen.Review : AppScreen.Start;
        if (HasResults && _plan is null)
            _ = CheckAsync();
    }
}
