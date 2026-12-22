using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Import;

internal sealed record ImportRecord(string Name, long Size, DateTime ModifiedUtc, string Hash, string? Journal);

internal sealed class ImportHistory
{
    private const string FileName = "import-history.json";

    private readonly string _path;
    private readonly Dictionary<(string Name, long Size, DateTime ModifiedUtc), ImportRecord> _byFile = [];
    private readonly HashSet<string> _hashes = [];
    private readonly HashSet<long> _sizes = [];

    private ImportHistory(string path) => _path = path;

    public static ImportHistory Load(string targetRoot)
    {
        var stateFolder = Path.Combine(Path.GetFullPath(targetRoot), Planner.StateFolder);
        var history = new ImportHistory(Path.Combine(stateFolder, FileName));
        var undone = new Dictionary<string, bool>();
        foreach (var record in JsonFile.Read<List<ImportRecord>>(history._path) ?? [])
            if (!WasUndone(record.Journal, stateFolder, undone))
                history.Add(record);
        return history;
    }

    public ImportRecord? Find(FileInfo file) => _byFile.GetValueOrDefault(KeyOf(file.Name, file.Length, file.LastWriteTimeUtc));
    public bool HasSize(long size) => _sizes.Contains(size);
    public bool Contains(string hash) => _hashes.Contains(hash);

    public void Add(ImportRecord record)
    {
        _byFile[KeyOf(record.Name, record.Size, record.ModifiedUtc)] = record;
        _hashes.Add(record.Hash);
        _sizes.Add(record.Size);
    }

    public void Save() => JsonFile.Write(_path, _byFile.Values);

    private static bool WasUndone(string? journal, string stateFolder, Dictionary<string, bool> checkedJournals)
    {
        if (journal is null)
            return false;
        if (!checkedJournals.TryGetValue(journal, out var undone))
            checkedJournals[journal] = undone = File.Exists(Path.Combine(stateFolder, journal + Executor.UndoneExtension));
        return undone;
    }

    private static (string, long, DateTime) KeyOf(string name, long size, DateTime modifiedUtc) => (name.ToUpperInvariant(), size, modifiedUtc);
}
