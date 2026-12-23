using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Planning;

namespace MediaSorter.App;

public sealed record NameStyleOption(string Label, DateNameStyle Style)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel
{
    private static readonly DateTime NameExampleDate = new(2016, 1, 14, 11, 52, 0);

    public static readonly IReadOnlyList<NameStyleOption> NameStyles =
        Enum.GetValues<DateNameStyle>().Select(s => new NameStyleOption(new FileNaming(s, WithTime: false).NameFor(NameExampleDate, hasTime: false), s)).ToList();

    public static int MaxNameTextLength => FileNaming.MaxTextLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameExample))]
    private bool _renameByDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameExample))]
    private NameStyleOption _selectedNameStyle = NameStyles[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameExample))]
    private bool _nameWithTime = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameExample))]
    private string? _nameText = "";

    public string NameExample => $"IMG_0001.jpg  →  {ChosenNaming.NameFor(NameExampleDate, hasTime: true)}.jpg";
    public bool IsNamingByDate => _plan?.Options.Naming is not null && FirstRenamed is not null;
    public string NamingNote
    {
        get
        {
            var kept = Rows.Count(r => r.KeepsNameWithoutDate);
            return $"Named by date, like “{FirstRenamed?.NewName}”."
                   + (kept > 0 ? $" {Count(kept, "file has", "files have")} no reliable date and keep{(kept == 1 ? "s its name" : " their names")}." : "");
        }
    }

    private FileNaming ChosenNaming => new(SelectedNameStyle.Style, NameWithTime, NameText ?? "");
    private FileNaming? Naming => RenameByDate ? ChosenNaming : null;
    private PlanRow? FirstRenamed => Rows.FirstOrDefault(r => r.Item.IsActionable && r.Item.Category == PlanCategory.Gallery && r.Item.Media.Date.IsCaptureDate);

    private void ApplyNamesAndCities()
    {
        if (IsBusy || IsSettingsOpen || _plan is null || _plan.Options.Naming == Naming && _plan.Options.Template == Template)
            return;
        if (Screen == AppScreen.Review && PlanReady)
            _ = ReplanAsync();
        else
            InvalidatePlan();
    }
}
