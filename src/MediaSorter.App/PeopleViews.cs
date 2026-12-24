using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.People;

namespace MediaSorter.App;

public sealed partial class PersonView : ObservableObject
{
    public const int TilesAtOnce = 200;

    private readonly ThumbnailSource _thumbnails;
    private readonly Action<PersonView> _renamed;
    private readonly Action _selectionChanged;
    private readonly List<IGrouping<KnownFile, FaceInFile>> _files;

    public PersonView(Person person, Thumbnail face, IReadOnlyList<string> knownNames, ThumbnailSource thumbnails, Action<PersonView> renamed, Action selectionChanged)
    {
        Person = person;
        Face = face;
        KnownNames = knownNames;
        _thumbnails = thumbnails;
        _renamed = renamed;
        _selectionChanged = selectionChanged;
        _name = person.Name;
        _files = [.. person.Faces.GroupBy(f => f.File).OrderBy(g => g.Key.ModifiedTicks)];
    }

    public Person Person { get; }
    public Thumbnail Face { get; }
    public IReadOnlyList<string> KnownNames { get; }
    public IReadOnlyList<PersonTile> Tiles { get; private set; } = [];
    public string Title => Person.IsNamed ? Person.Name : "Who is this?";
    public string CountText
    {
        get
        {
            int videos = _files.Count(f => f.Key.Type.Kind == MediaKind.Video), photos = _files.Count - videos;
            return string.Join(", ", new[] { Describe(photos, "photo"), Describe(videos, "video") }.Where(t => t.Length > 0));
        }
    }
    public bool HasMoreTiles => Tiles.Count < _files.Count;
    public string MoreTilesLabel => $"Show more ({_files.Count - Tiles.Count:N0} left)";
    public int SelectedCount => Tiles.Count(t => t.IsSelected);
    public IEnumerable<KnownFace> SelectedFaces => Tiles.Where(t => t.IsSelected).SelectMany(t => t.Faces);

    [ObservableProperty] private string? _name;

    public void CommitName()
    {
        if ((Name ?? "").Trim() != Person.Name)
            _renamed(this);
    }

    public void ShowMoreTiles()
    {
        Tiles = [.. Tiles, .. _files.Skip(Tiles.Count).Take(TilesAtOnce).Select(f => new PersonTile(f.Key, [.. f.Select(s => s.Face)], _thumbnails, _selectionChanged))];
        foreach (var name in new[] { nameof(Tiles), nameof(HasMoreTiles), nameof(MoreTilesLabel) })
            OnPropertyChanged(name);
    }

    private static string Describe(int count, string what) => count switch
    {
        0 => "",
        1 => $"1 {what}",
        _ => $"{count:N0} {what}s"
    };
}

public sealed partial class PersonTile(KnownFile file, IReadOnlyList<KnownFace> faces, ThumbnailSource thumbnails, Action selectionChanged) : ObservableObject
{
    private const int ThumbnailWidth = 260;

    public IReadOnlyList<KnownFace> Faces { get; } = faces;
    public Thumbnail Thumbnail { get; } = new(file.Path, file.Type.Format, ThumbnailWidth, thumbnails);
    public string Path => file.Path;
    public string Name => System.IO.Path.GetFileName(file.Path);
    public string Folder => System.IO.Path.GetDirectoryName(file.Path) ?? "";
    public bool IsVideo => file.Type.Kind == MediaKind.Video;

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}
