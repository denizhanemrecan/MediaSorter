using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    public ObservableCollection<DuplicateGroupView> ExactGroups { get; } = [];
    public ObservableCollection<DuplicateGroupView> SimilarGroups { get; } = [];
    public ObservableCollection<DuplicateGroupView> SamePixelsGroups { get; } = [];

    [ObservableProperty] private string _workingTitle = CheckingTitle;
    [ObservableProperty] private string _workingHint = CheckingHint;
    [ObservableProperty] private string _duplicatesHeadline = "";
    [ObservableProperty] private string _duplicatesDetail = "";
    [ObservableProperty] private string _similarNote = "";
    [ObservableProperty] private bool _showExactSets;
    [ObservableProperty] private DeletePrompt? _deletePrompt;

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
        0 => "Tick the files you want to set aside or delete",
        1 => "Set aside 1 file",
        var n => $"Set aside {n:N0} files"
    };
    public string ExactLabel => ExactExtraCount == 1
        ? $"Set aside the identical copy ({DuplicateTile.FormatSize(ExactExtraBytes)})"
        : $"Set aside {ExactExtraCount:N0} identical copies ({DuplicateTile.FormatSize(ExactExtraBytes)})";
    public string SimilarLabel => SelectedSimilarCount switch
    {
        0 => "Tick the files you want to set aside or delete",
        1 => "Set aside 1 selected file",
        var n => $"Set aside {n:N0} selected files"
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
        var picked = await _folders.PickManyAsync("Choose folders to search for duplicates");
        if (picked.Count == 0)
            return;
        AddNewSources(picked);
        await FindDuplicates();
    }

    [RelayCommand]
    private async Task FindDuplicates()
    {
        if (IsBusy || !CanLookForDuplicates)
            return;
        if (string.IsNullOrWhiteSpace(TargetRoot))
            TargetRoot = DefaultTarget(Sources[0]);

        var previous = Screen == AppScreen.Duplicates ? (HasResults ? AppScreen.Review : AppScreen.Start) : Screen;
        WorkingTitle = "Looking for duplicates…";
        WorkingHint = "Identical copies are found quickly. Comparing how photos and videos look takes a few minutes on a big folder.";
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
            var view = new DuplicateGroupView(group, _thumbnails, OnDuplicatesChanged);
            foreach (var tile in view.Tiles.Skip(1))
                tile.IsSelected = true;
            SamePixelsGroups.Add(view);
        }
        foreach (var group in report.Exact)
            ExactGroups.Add(new DuplicateGroupView(group, _thumbnails, OnDuplicatesChanged));
        foreach (var group in report.Similar)
            SimilarGroups.Add(new DuplicateGroupView(group, _thumbnails, OnDuplicatesChanged));

        DuplicatesHeadline = ExactExtraCount switch
        {
            0 => "No identical copies found",
            1 => "1 identical copy found",
            var n => $"{n:N0} identical copies found"
        };
        DuplicatesDetail = ExactExtraCount == 0
            ? $"{report.FilesScanned:N0} files compared."
            : $"{report.FilesScanned:N0} files compared. One file of each set stays where it is; the copies can go to the Duplicates folder, where Undo puts them back, or be deleted for good.";
        SimilarNote = report.SimilarSkippedReason is { } reason
            ? $"Look-alikes were not compared: {reason}."
            : report.Similar.Count == 0
                ? "No look-alikes found."
                : "These look alike, but some may be edits or other versions you want to keep. Nothing is ticked: choose which one to keep and tick the ones to set aside or delete.";
        if (report.OnlyCheckedForIdentical.Count > 0)
            SimilarNote += $" Checked only for identical copies, because the picture is unreadable or nearly blank: {report.DescribeOnlyCheckedForIdentical()}.";
        OnDuplicatesChanged();
    }

    [RelayCommand]
    private Task SetAsideExact() => MoveDuplicates(ExactExtras(), ExactGroups);

    [RelayCommand]
    private Task SetAsideSamePixels() => MoveDuplicates(Ticked(SamePixelsGroups), SamePixelsGroups);

    [RelayCommand]
    private Task SetAsideSimilar() => MoveDuplicates(Ticked(SimilarGroups), SimilarGroups);

    [RelayCommand]
    private void DeleteExact() => AskToDelete(ExactExtras(), DuplicateKind.Exact, ExactGroups);

    [RelayCommand]
    private void DeleteSamePixels() => AskToDelete(Ticked(SamePixelsGroups), DuplicateKind.SamePixels, SamePixelsGroups);

    [RelayCommand]
    private void DeleteSimilar() => AskToDelete(Ticked(SimilarGroups), DuplicateKind.Similar, SimilarGroups);

    private List<PickedDuplicate> ExactExtras() =>
        ExactGroups.SelectMany(g => g.Tiles.Skip(1).Select(t => new PickedDuplicate(t, new DuplicateMove(t.File, g.Keep.File)))).ToList();

    private static List<PickedDuplicate> Ticked(IEnumerable<DuplicateGroupView> groups) =>
        groups.SelectMany(g => g.Tiles.Where(t => t.IsSelected && t != g.Keep).Select(t => new PickedDuplicate(t, new DuplicateMove(t.File, g.Keep.File)))).ToList();

    private void AskToDelete(List<PickedDuplicate> picked, DuplicateKind kind, ObservableCollection<DuplicateGroupView> groups)
    {
        if (!IsBusy && picked.Count > 0)
            DeletePrompt = new DeletePrompt(picked, kind, groups);
    }

    [RelayCommand]
    private void CancelDelete() => DeletePrompt = null;

    [RelayCommand]
    private async Task ConfirmDelete()
    {
        if (IsBusy || DeletePrompt is not { } prompt)
            return;
        DeletePrompt = null;
        await RunBusy("Deleting", async ct =>
        {
            var progress = ProgressReporter();
            var result = await Task.Run(() => DuplicateDeleter.DeleteAsync(prompt.Picked.Select(p => p.Move).ToList(), prompt.Kind, TargetRoot, progress, ct), ct);
            foreach (var error in result.Errors)
                Log(error);
            Status = $"{(result.Deleted == 1 ? "1 file" : $"{result.Deleted:N0} files")} deleted, {DuplicateTile.FormatSize(result.FreedBytes)} freed{(result.Errors.Count > 0 ? $", {result.Errors.Count:N0} skipped (see log)" : "")}.";
            Log(Status);
        });
        RemoveGone(prompt.Picked, prompt.Groups, "Identical copies deleted", gone => $"{gone:N0} deleted permanently.");
    }

    private async Task MoveDuplicates(List<PickedDuplicate> picked, ObservableCollection<DuplicateGroupView> groups)
    {
        if (IsBusy || picked.Count == 0)
            return;
        await RunBusy("Setting aside", async ct =>
        {
            var progress = ProgressReporter();
            var result = await Task.Run(() => DuplicateMover.MoveAsync(picked.Select(p => p.Move).ToList(), TargetRoot, progress, ct), ct);
            foreach (var error in result.Errors)
                Log(error);
            Status = $"{(result.Succeeded == 1 ? "1 file" : $"{result.Succeeded:N0} files")} moved to Duplicates{(result.Failed > 0 ? $", {result.Failed:N0} skipped (see log)" : "")}. Undo puts them back.";
        });
        RemoveGone(picked, groups, "Identical copies set aside", gone => $"{gone:N0} moved to the Duplicates folder in {TargetRoot}. Undo last run puts them back.");
    }

    private void RemoveGone(IReadOnlyList<PickedDuplicate> picked, ObservableCollection<DuplicateGroupView> groups, string allGone, Func<int, string> describe)
    {
        var gone = picked.Where(p => !File.Exists(p.Move.File.Path)).Select(p => p.Tile).ToHashSet();
        if (gone.Count == 0)
            return;
        _plan = null;
        PlanReady = false;
        foreach (var group in groups.ToList())
        {
            group.Remove(gone);
            if (group.Tiles.Count < 2)
                groups.Remove(group);
        }
        if (groups == ExactGroups)
        {
            DuplicatesHeadline = ExactExtraCount == 0 ? allGone : $"{ExactExtraCount:N0} identical copies left";
            DuplicatesDetail = describe(gone.Count);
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
