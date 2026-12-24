using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaSorter.Core.People;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    private const int PeopleAtOnce = 120;
    private const int FaceSide = 160;

    private readonly Dictionary<KnownFace, Thumbnail> _faceThumbnails = [];
    private PeopleLibrary? _library;
    private IReadOnlyList<Person> _people = [];
    private AppScreen _screenBeforePeople;
    private int _peopleShown = PeopleAtOnce;

    public ObservableCollection<PersonView> People { get; } = [];

    [ObservableProperty] private string _peopleNote = "";
    [ObservableProperty] private bool _isAskingToForgetFaces;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenPerson), nameof(CanCopyPerson), nameof(CopyPersonLabel), nameof(TakeOutLabel), nameof(HasSelectedTiles))]
    private PersonView? _openPerson;

    [ObservableProperty] private bool _showsSeenOnce;

    public bool HasFaceData => _library is { Files.Count: > 0 };
    public bool HasOpenPerson => OpenPerson is not null;
    public bool HasNoFaceModels => FaceReader.Locate() is null;
    public bool CanLookForFaces => HasFfmpeg && !HasNoFaceModels;
    public string PeopleProblem => !HasFfmpeg ? $"Looking for faces needs ffmpeg, which is not installed ({FfmpegTools.InstallCommand})."
        : HasNoFaceModels ? "The face files that belong to MediaSorter are missing. Install MediaSorter again."
        : "";
    public bool HasPeopleProblem => PeopleProblem.Length > 0;
    public string PeopleHeadline => !HasFaceData ? "Find the people in your photos and videos"
        : RepeatedPeople.Count() switch { 0 => "Nobody was seen more than once", 1 => "1 person", var n => $"{n:N0} people" };
    public string PeopleDetail => !HasFaceData
        ? "MediaSorter looks for faces and puts pictures of the same person together. You name each person once."
        : "Type a name under a face. Give two groups the same name to join them. The groups are guesses: open one to take out wrong pictures.";
    public string LookForFacesLabel => HasSources ? $"Look for faces in {Count(Sources.Count, "folder", "folders")}" : "Choose folders";
    public bool HasMorePeople => ListedPeople.Count() > People.Count;
    public string MorePeopleLabel => $"Show more people ({ListedPeople.Count() - People.Count:N0} left)";
    public bool HasSeenOnce => _people.Count > RepeatedPeople.Count();
    public string SeenOnceLabel => $"Also show people seen only once ({_people.Count - RepeatedPeople.Count():N0})";
    public bool HasSelectedTiles => OpenPerson is { SelectedCount: > 0 };
    public string TakeOutLabel => OpenPerson is { SelectedCount: > 0 and var n } person
        ? $"Not {(person.Person.IsNamed ? person.Person.Name : "this person")} ({n:N0})"
        : "Tick wrong pictures to take them out";
    public bool CanCopyPerson => OpenPerson is { Person.IsNamed: true };
    public string CopyPersonLabel => OpenPerson is { Person: { IsNamed: true } person }
        ? $"Copy {Count(person.Files.Count, "file", "files")} ({DuplicateTile.FormatSize(person.Files.Sum(f => f.Size))}) to People › {person.Name}"
        : "Name this person to copy the files";

    private IEnumerable<Person> RepeatedPeople => _people.Where(IsRepeated);
    private IEnumerable<Person> ListedPeople => _people.Where(p => ShowsSeenOnce || IsRepeated(p));

    private static bool IsRepeated(Person person) => person.IsNamed || person.Files.Count > 1;

    partial void OnShowsSeenOnceChanged(bool value) => ShowPeople();

    [RelayCommand]
    private async Task ShowPeopleScreen()
    {
        if (IsBusy)
            return;
        if (Screen != AppScreen.People)
            _screenBeforePeople = Screen;
        PeopleNote = "";
        IsDetailsOpen = false;
        await LoadPeopleAsync();
        Screen = AppScreen.People;
    }

    [RelayCommand]
    private async Task LookForFaces()
    {
        if (IsBusy || !CanLookForFaces)
            return;
        if (!HasSources)
        {
            var picked = await _folders.PickManyAsync("Choose folders to look for faces in");
            if (picked.Count == 0)
                return;
            AddNewSources(picked);
        }

        WorkingTitle = "Looking for faces…";
        WorkingHint = "The first time takes a while on a big folder. You can cancel at any moment and go on later: files already looked at are remembered.";
        Screen = AppScreen.Working;
        PeopleNote = "";
        await RunBusy("Looking for faces", async ct =>
        {
            var progress = ProgressReporter();
            var sources = Sources.ToList();
            var result = await Task.Run(async () =>
            {
                using var reader = new FaceReader(FaceReader.Locate()!);
                return await PeopleScan.RunAsync(PeopleLibrary.Load(), sources, Ffmpeg, reader, progress, ct);
            }, ct);
            LogSkipped(SkipSource.People, result.Skipped);
            PeopleNote = $"{Count(result.Looked, "new file", "new files")} looked at, faces found in {result.WithFaces:N0}.{(result.Unchanged > 0 ? $" {Count(result.Unchanged, "file was", "files were")} already known." : "")}";
            Status = PeopleNote;
        });
        if (Status == "Cancelled.")
            PeopleNote = "Stopped. What was found so far is kept; look again to go on.";
        await LoadPeopleAsync();
        Screen = AppScreen.People;
    }

    [RelayCommand]
    private void ShowPerson(PersonView person)
    {
        if (person.Tiles.Count == 0)
            person.ShowMoreTiles();
        OpenPerson = person;
    }

    [RelayCommand]
    private void ClosePerson() => OpenPerson = null;

    [RelayCommand]
    private void ShowMoreTiles() => OpenPerson?.ShowMoreTiles();

    [RelayCommand]
    private void ShowMorePeople()
    {
        _peopleShown += PeopleAtOnce;
        ShowPeople();
    }

    [RelayCommand]
    private Task TakeOutSelected() => OpenPerson is not { SelectedCount: > 0 } open ? Task.CompletedTask : ChangePeopleAsync(library =>
    {
        int count = open.SelectedCount;
        library.TakeOut(open.Person.Id, [.. open.SelectedFaces]);
        PeopleNote = $"{Count(count, "picture", "pictures")} taken out and grouped again.";
        return open.Person.Id;
    });

    [RelayCommand]
    private async Task CopyPerson()
    {
        if (IsBusy || OpenPerson is not { Person: { IsNamed: true } person })
            return;
        if (string.IsNullOrWhiteSpace(TargetRoot))
            TargetRoot = HasSources ? DefaultTarget(Sources[0]) : await _folders.PickOneAsync("Choose where the People folder goes") ?? "";
        if (string.IsNullOrWhiteSpace(TargetRoot))
            return;
        await RunBusy("Copying", async ct =>
        {
            var progress = ProgressReporter();
            var copy = await Task.Run(() => PeopleCopier.CopyAsync(person, TargetRoot, progress, ct), ct);
            LogSkipped(SkipSource.Working, copy.Result.Skipped);
            PeopleNote = $"{Count(copy.Result.Succeeded, "file", "files")} copied to {copy.Folder}{(copy.AlreadyThere > 0 ? $", {copy.AlreadyThere:N0} already there" : "")}. The originals stay where they are; Undo last run removes the copies.";
            Status = PeopleNote;
        });
    }

    [RelayCommand]
    private void AskToForgetFaces() => IsAskingToForgetFaces = !IsBusy;

    [RelayCommand]
    private void KeepFaces() => IsAskingToForgetFaces = false;

    [RelayCommand]
    private async Task ForgetFaces()
    {
        IsAskingToForgetFaces = false;
        await RunBusy("Deleting face data", async ct =>
        {
            await Task.Run(() => PeopleLibrary.DeleteAll(), ct);
            _library = null;
            Status = "All face data is deleted.";
        });
        await LoadPeopleAsync();
        PeopleNote = Status;
    }

    [RelayCommand]
    private void LeavePeople()
    {
        OpenPerson = null;
        People.Clear();
        _people = [];
        _library = null;
        _faceThumbnails.Clear();
        Screen = _screenBeforePeople is AppScreen.Working or AppScreen.People ? AppScreen.Start : _screenBeforePeople;
        RecheckIfStale();
    }

    private async Task LoadPeopleAsync()
    {
        OpenPerson = null;
        People.Clear();
        _peopleShown = PeopleAtOnce;
        try
        {
            (_library, _people) = await Task.Run(() =>
            {
                var library = PeopleLibrary.Load();
                return (library, PresentPeople(library));
            });
        }
        catch (IOException ex)
        {
            _library = null;
            _people = [];
            PeopleNote = ex.Message;
            Log(ex.Message);
        }
        ShowPeople();
    }

    private async Task ChangePeopleAsync(Func<PeopleLibrary, int> change)
    {
        if (IsBusy || _library is not { } library)
            return;
        int kept = 0;
        await RunBusy("Saving", async ct =>
        {
            kept = change(library);
            _people = await Task.Run(() =>
            {
                library.Save();
                return PresentPeople(library);
            }, ct);
            Status = PeopleNote;
        });
        bool wasOpen = HasOpenPerson;
        ShowPeople();
        if (wasOpen && People.FirstOrDefault(p => p.Person.Id == kept) is { } person)
            ShowPerson(person);
        else
            OpenPerson = null;
    }

    private void Rename(PersonView view) => _ = ChangePeopleAsync(library =>
    {
        int kept = library.Name(view.Person.Id, view.Name ?? "");
        PeopleNote = kept != view.Person.Id ? $"Joined with {library.NameOf(kept)}." : "";
        return kept;
    });

    private static IReadOnlyList<Person> PresentPeople(PeopleLibrary library)
    {
        var present = library.Files.AsParallel().Where(f => File.Exists(f.Path)).ToHashSet();
        return [.. library.People.Select(p => new Person(p.Id, p.Name, [.. p.Faces.Where(f => present.Contains(f.File))])).Where(p => p.Faces.Count > 0)];
    }

    private void ShowPeople()
    {
        var places = People.Select((p, i) => (p.Person.Id, i)).ToDictionary(p => p.Id, p => p.i);
        var names = _people.Where(p => p.IsNamed).Select(p => p.Name).ToList();
        var shown = ListedPeople.OrderBy(p => places.GetValueOrDefault(p.Id, int.MaxValue)).Take(_peopleShown).ToList();
        People.Clear();
        foreach (var person in shown)
            People.Add(new PersonView(person, FaceOf(person), names, _thumbnails, Rename, OnTilesSelected));
        foreach (var name in new[] { nameof(HasFaceData), nameof(PeopleHeadline), nameof(PeopleDetail), nameof(LookForFacesLabel), nameof(HasMorePeople), nameof(MorePeopleLabel), nameof(HasSeenOnce), nameof(SeenOnceLabel) })
            OnPropertyChanged(name);
    }

    private Thumbnail FaceOf(Person person)
    {
        var (file, face) = person.Cover;
        if (!_faceThumbnails.TryGetValue(face, out var thumbnail))
            _faceThumbnails[face] = thumbnail = new Thumbnail(() => _thumbnails.LoadFaceAsync(file, face, FaceSide));
        return thumbnail;
    }

    private void OnTilesSelected()
    {
        OnPropertyChanged(nameof(TakeOutLabel));
        OnPropertyChanged(nameof(HasSelectedTiles));
    }
}
