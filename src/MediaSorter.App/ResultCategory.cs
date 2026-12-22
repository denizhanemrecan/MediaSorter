using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaSorter.App;

public sealed partial class ResultCategory(string label, string hint, string toneKey, Func<PlanRow, bool> matches) : ObservableObject
{
    public string Label { get; } = label;
    public Brush Tone { get; } = (Brush)Application.Current.FindResource(toneKey);
    public Func<PlanRow, bool> Matches { get; } = matches;

    public bool IsProblem { get; init; } = true;
    public ICommand? Fix { get; init; }

    [ObservableProperty] private string _hint = hint;
    [ObservableProperty] private string? _fixLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _count;

    public bool IsEmpty => Count == 0;
}
