using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Skips;

namespace MediaSorter.App;

public enum SkipSource
{
    Checking,
    Working,
    Repairing,
    Duplicates,
    People
}

public sealed class SkipGroupView(SkipGroup group)
{
    private const int MaxListedFiles = 200;

    public string Explanation { get; } = group.Explain();
    public string Formats { get; } = group.Formats;
    public IReadOnlyList<string> Files { get; } = group.Files.Take(MaxListedFiles).Select(f => f.Path).ToList();
    public string MoreFiles { get; } = group.Files.Count > MaxListedFiles ? $"and {group.Files.Count - MaxListedFiles:N0} more" : "";
}

public sealed partial class SkipsViewModel : ObservableObject
{
    private readonly Dictionary<SkipSource, IReadOnlyList<SkippedFile>> _bySource = [];
    private readonly IReportDelivery _delivery;
    private readonly ReportChoice _choice;

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _reportStatus = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReportOpen), nameof(ReportBody))]
    private SkipReport? _report;

    public SkipsViewModel(IReportDelivery delivery, ReportChoice choice)
    {
        _delivery = delivery;
        _choice = choice;
        choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanReport));
    }

    public IReadOnlyList<SkippedFile> Files { get; private set; } = [];
    public IReadOnlyList<SkipGroupView> Groups { get; private set; } = [];
    public bool HasAny => Files.Count > 0;
    public bool CanReport => _choice.OffersReports && SkipReport.IsUseful(Files);
    public bool IsReportOpen => Report is not null;
    public string ReportBody => Report?.Body ?? "";
    public string ToggleLabel => IsExpanded ? "Hide reasons" : "Show reasons";
    public string Headline
    {
        get
        {
            int count = Files.Select(f => f.Path).Distinct().Count();
            return count == 1 ? "1 file couldn't be fully handled" : $"{count:N0} files couldn't be fully handled";
        }
    }

    public void Show(SkipSource source, IEnumerable<SkippedFile> files)
    {
        _bySource[source] = files.ToList();
        Refresh();
    }

    public void Clear()
    {
        _bySource.Clear();
        IsExpanded = false;
        Refresh();
    }

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ToggleLabel));

    private void Refresh()
    {
        Files = _bySource.OrderBy(s => s.Key).SelectMany(s => s.Value).ToList();
        Groups = SkipGroup.Of(Files).Select(g => new SkipGroupView(g)).ToList();
        foreach (var name in new[] { nameof(Files), nameof(Groups), nameof(HasAny), nameof(CanReport), nameof(Headline) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void OpenReport()
    {
        ReportStatus = "";
        Report = SkipReport.Create(Files);
    }

    [RelayCommand]
    private void CloseReport() => Report = null;

    [RelayCommand]
    private async Task ContinueOnGitHub()
    {
        if (Report is { } report)
            ReportStatus = await _delivery.OpenPageAsync(report.IssuePage)
                ? "Opened in your browser. It is sent only when you submit it there."
                : "The browser could not be opened. Copy the report instead.";
    }

    [RelayCommand]
    private async Task CopyReport()
    {
        if (Report is not { } report)
            return;
        await _delivery.CopyAsync($"{report.Title}\n\n{report.Body}");
        ReportStatus = "Copied.";
    }
}
