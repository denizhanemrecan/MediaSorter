using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    private readonly HashSet<ClutterKind> _setAsideKinds = [.. ClutterText.Kinds];
    private readonly HashSet<string> _keptInGallery = new(PathRules.Comparer);
    private Planner _planner = new();

    public IReadOnlyList<ResultCategory> SetAsideGroups { get; private set; } = [];
    public bool HasSetAsideGroups => SetAsideGroups.Any(g => !g.IsEmpty);

    private void WireSetAside()
    {
        SetAsideGroups =
        [
            CreateSetAsideGroup(ClutterKind.Screenshot, "Screenshots and recordings"),
            CreateSetAsideGroup(ClutterKind.WhatsApp, "From WhatsApp"),
            CreateSetAsideGroup(ClutterKind.Blurry, "Maybe blurry")
        ];
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(IsBusy) or nameof(PlanReady)))
                return;
            foreach (var group in SetAsideGroups)
                ((IRelayCommand)group.Fix!).NotifyCanExecuteChanged();
            ToggleKeepCommand.NotifyCanExecuteChanged();
        };
    }

    private ResultCategory CreateSetAsideGroup(ClutterKind kind, string label)
    {
        ResultCategory? group = null;
        group = new ResultCategory(label, HintFor(kind), "Info", r => r.Clutter == kind && r.Item.IsActionable && !r.IsBroken)
        {
            IsProblem = false,
            FixLabel = SwitchLabelFor(kind),
            Fix = new AsyncRelayCommand(() => ToggleGroupAsync(kind, group!), CanExecute)
        };
        return group;
    }

    private string SwitchLabelFor(ClutterKind kind) => _setAsideKinds.Contains(kind) ? "Keep in Gallery" : "Keep apart";

    private string HintFor(ClutterKind kind)
    {
        var place = _setAsideKinds.Contains(kind) ? $"Go to {Path.Combine(Planner.SetAsideFolder, kind.FolderName())}." : "Stay in Gallery with the rest.";
        return kind == ClutterKind.Blurry ? $"{place} This is a guess, so have a look first." : place;
    }

    private async Task ToggleGroupAsync(ClutterKind kind, ResultCategory group)
    {
        if (!_setAsideKinds.Remove(kind))
            _setAsideKinds.Add(kind);
        _keptInGallery.ExceptWith(Rows.Where(r => r.Clutter == kind).Select(r => r.SourcePath));
        group.FixLabel = SwitchLabelFor(kind);
        group.Hint = HintFor(kind);
        await ReplanAsync();
        RowsView.Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanToggleKeep))]
    private Task ToggleKeep(PlanRow row)
    {
        if (!_keptInGallery.Remove(row.SourcePath))
            _keptInGallery.Add(row.SourcePath);
        return ReplanAsync();
    }

    private bool CanToggleKeep(PlanRow? row) => CanExecute();

    private Task ReplanAsync() => RunBusy("Updating", async ct =>
    {
        if (_plan is not { } current)
            return;
        var options = BuildOptions();
        var plan = await Task.Run(() => _planner.Replan(current, options, ct), ct);
        _plan = plan;
        for (int i = 0; i < Rows.Count; i++)
            Rows[i].Update(plan.Items[i], _keptInGallery.Contains(Rows[i].SourcePath));
        QueueCounts();
        Status = "Review the plan, then press " + Verb + ".";
    });
}
