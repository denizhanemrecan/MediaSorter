using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Duplicates;

namespace MediaSorter.App;

public sealed partial class DuplicateGroupView : ObservableObject
{
    private readonly Action _selectionChanged;

    public DuplicateGroupView(DuplicateGroup group, ThumbnailSource thumbnails, Action selectionChanged)
    {
        _selectionChanged = selectionChanged;
        Kind = group.Kind;
        Tiles = [new DuplicateTile(group.Keep, this, thumbnails), .. group.Extras.Select(f => new DuplicateTile(f, this, thumbnails))];
        _keep = Tiles[0];
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public DuplicateKind Kind { get; }
    public IReadOnlyList<DuplicateTile> Tiles { get; private set; }
    public string KeepName => Path.GetFileName(Keep.File.Path);
    public string Summary => Tiles.Count == 2
        ? $"1 copy of {KeepName}"
        : $"{Tiles.Count - 1} copies of {KeepName}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepName), nameof(Summary))]
    private DuplicateTile _keep;

    partial void OnKeepChanged(DuplicateTile? oldValue, DuplicateTile newValue)
    {
        newValue.IsSelected = false;
        oldValue?.Refresh();
        newValue.Refresh();
        _selectionChanged();
    }

    public IEnumerable<DuplicateMove> SelectedMoves =>
        Tiles.Where(t => t.IsSelected && t != Keep).Select(t => new DuplicateMove(t.File, Keep.File));

    public int SelectedCount => Tiles.Count(t => t.IsSelected && t != Keep);

    internal void OnSelectionChanged() => _selectionChanged();

    public void Remove(IReadOnlyCollection<DuplicateTile> moved)
    {
        Tiles = Tiles.Where(t => !moved.Contains(t)).ToList();
        OnPropertyChanged(nameof(Tiles));
        OnPropertyChanged(nameof(Summary));
    }
}

public sealed partial class DuplicateTile(DuplicateFile file, DuplicateGroupView group, ThumbnailSource thumbnails) : ObservableObject
{
    private const int ThumbnailWidth = 260;

    public DuplicateFile File { get; } = file;
    public DuplicateGroupView Group { get; } = group;
    public Thumbnail Thumbnail { get; } = new(file.Path, file.Type.Format, ThumbnailWidth, thumbnails);
    public string Name => Path.GetFileName(File.Path);
    public string Folder => Path.GetDirectoryName(File.Path) ?? "";
    public string Size => FormatSize(File.Size);
    public string Resolution => File.Width > 0 ? $"{File.Width}×{File.Height}" : "";
    public string Match => File.Similarity >= 1 ? "" : $"{File.Similarity:P0} alike";
    public bool IsDamaged => File.IsDamaged;
    public string FileInfoText => File.Width == 0 ? "" : (File.HasCaptureDate, File.HasLocation) switch
    {
        (true, true) => "has date and location",
        (true, false) => "has date, no location",
        (false, true) => "has location, no date",
        _ => "no date or location"
    };

    public bool IsKeep
    {
        get => Group.Keep == this;
        set
        {
            if (value)
                Group.Keep = this;
        }
    }

    public bool CanSelect => !IsKeep;

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => Group.OnSelectionChanged();

    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsKeep));
        OnPropertyChanged(nameof(CanSelect));
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):N1} MB",
        _ => $"{bytes / 1024.0:N0} KB"
    };
}
