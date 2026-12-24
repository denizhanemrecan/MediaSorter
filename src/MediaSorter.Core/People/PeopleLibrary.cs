using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

public sealed class PeopleLibrary
{
    private const int CurrentVersion = 1;
    private const string FileName = "faces.json";
    private const string LockName = "faces";

    private readonly string _folder;
    private readonly Dictionary<string, KnownFile> _files;
    private readonly Dictionary<int, string> _names;
    private int _nextPerson;

    private sealed record Saved(int Version, int NextPerson, Dictionary<int, string> Names, List<KnownFile> Files);

    private PeopleLibrary(string folder, Saved? saved)
    {
        _folder = folder;
        _files = (saved?.Files ?? []).ToDictionary(f => f.Path, PathRules.Comparer);
        _names = saved?.Names ?? [];
        _nextPerson = saved?.NextPerson ?? 1;
    }

    public static string DefaultFolder => Path.Combine(AppFolder.Path, "people");

    public static bool Exists(string? folder = null) => File.Exists(Path.Combine(folder ?? DefaultFolder, FileName));

    public IReadOnlyCollection<KnownFile> Files => _files.Values;

    public IReadOnlyList<Person> People => Faces
        .Where(f => f.Face.Person is not null)
        .GroupBy(f => f.Face.Person!.Value)
        .Select(g => new Person(g.Key, _names.GetValueOrDefault(g.Key, ""), g.ToList()))
        .OrderByDescending(p => p.IsNamed)
        .ThenByDescending(p => p.Files.Count)
        .ThenBy(p => p.Id)
        .ToList();

    internal IEnumerable<FaceInFile> Faces => _files.Values.SelectMany(f => f.Faces.Select(face => new FaceInFile(f, face)));

    public static PeopleLibrary Load(string? folder = null)
    {
        folder ??= DefaultFolder;
        var path = Path.Combine(folder, FileName);
        var saved = JsonFile.Read<Saved>(path);
        if (saved is null && File.Exists(path))
            throw new IOException($"The saved faces in {path} could not be read. Try again, or delete the face data and look for faces again.");
        return new PeopleLibrary(folder, saved?.Version == CurrentVersion ? saved : null);
    }

    public static void DeleteAll(string? folder = null)
    {
        folder ??= DefaultFolder;
        if (!Directory.Exists(folder))
            return;
        using (RunLock.Acquire(folder, LockName))
            foreach (var file in Directory.EnumerateFiles(folder, FileName + "*"))
                File.Delete(file);
        if (!Directory.EnumerateFileSystemEntries(folder).Any(e => Path.GetFileName(e) != LockName + ".lock"))
            Directory.Delete(folder, recursive: true);
    }

    public void Save()
    {
        using var _ = Lock();
        SaveLocked();
    }

    internal RunLock Lock() => RunLock.Acquire(_folder, LockName);

    internal void SaveLocked() => JsonFile.Write(Path.Combine(_folder, FileName), new Saved(CurrentVersion, _nextPerson, _names, [.. _files.Values]));

    public Person? Find(int id) => People.FirstOrDefault(p => p.Id == id);

    public string NameOf(int person) => _names.GetValueOrDefault(person, "");

    public int Name(int person, string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            _names.Remove(person);
            return person;
        }
        int? sameName = _names.Where(n => n.Key != person && string.Equals(n.Value, name, StringComparison.CurrentCultureIgnoreCase)).Select(n => (int?)n.Key).FirstOrDefault();
        if (sameName is { } known)
        {
            Join(person, known);
            return known;
        }
        _names[person] = name;
        return person;
    }

    public void Join(int from, int into)
    {
        foreach (var (_, face) in Faces)
        {
            if (face.NotPeople.Remove(from))
                face.NotPeople.Add(into);
            if (face.Person == from)
                face.Person = into;
            if (face.Person == into)
                face.NotPeople.Remove(into);
        }
        if (_names.Remove(from, out var name))
            _names.TryAdd(into, name);
    }

    public void TakeOut(int person, IEnumerable<KnownFace> faces)
    {
        foreach (var face in faces.Where(f => f.Person == person))
        {
            face.Person = null;
            face.NotPeople.Add(person);
        }
        Group();
    }

    public void Group(CancellationToken ct = default)
    {
        PeopleGrouping.Group([.. Faces], NewPerson, Join, _names.ContainsKey, ct);
        ForgetEmptyPeople();
    }

    internal KnownFile? At(string path) => _files.GetValueOrDefault(path);

    internal void Put(KnownFile file) => _files[file.Path] = file;

    internal void Remove(string path) => _files.Remove(path);

    internal void MoveTo(KnownFile file, string path, long modifiedTicks)
    {
        _files.Remove(file.Path);
        file.Path = path;
        file.ModifiedTicks = modifiedTicks;
        _files[path] = file;
    }

    private int NewPerson() => _nextPerson++;

    private void ForgetEmptyPeople()
    {
        var present = Faces.Select(f => f.Face.Person).OfType<int>().ToHashSet();
        foreach (var id in _names.Keys.Where(id => !present.Contains(id)).ToList())
            _names.Remove(id);
        foreach (var (_, face) in Faces)
            face.NotPeople.IntersectWith(present);
    }
}
