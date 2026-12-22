using MediaSorter.Core.Analysis;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Planning;

internal sealed class DateNamer
{
    private static readonly TimeSpan SameShotTolerance = TimeSpan.FromSeconds(10);

    private sealed record Shot(DateTime Date, string Name);

    private readonly FileNaming _naming;
    private readonly Dictionary<string, Shot?> _owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Shot> _shotsBySource = new(PathRules.Comparer);
    private readonly Dictionary<string, int> _lastNumbers = new(StringComparer.OrdinalIgnoreCase);

    public DateNamer(FileNaming naming, IEnumerable<string> existingFiles)
    {
        _naming = naming;
        foreach (var file in existingFiles)
            _owners[WithoutExtension(file)] = null;
    }

    public string NameFor(MediaInfo info, string folder)
    {
        var source = WithoutExtension(info.Path);
        if (_shotsBySource.TryGetValue(source, out var known) && (known.Date - info.Date.Value).Duration() <= SameShotTolerance && TryOwn(folder, known))
            return known.Name;

        var shot = NewShot(info.Date, folder);
        _shotsBySource.TryAdd(source, shot);
        return shot.Name;
    }

    private Shot NewShot(ResolvedDate date, string folder)
    {
        var name = _naming.NameFor(date.Value, date.HasTime);
        var numbered = Path.Combine(folder, name);
        var shot = new Shot(date.Value, name);
        for (int n = _lastNumbers.GetValueOrDefault(numbered, 1); !TryOwn(folder, shot); _lastNumbers[numbered] = n)
            shot = shot with { Name = $"{name} ({++n})" };
        return shot;
    }

    private bool TryOwn(string folder, Shot shot)
    {
        var path = Path.Combine(folder, shot.Name);
        return _owners.TryAdd(path, shot) || ReferenceEquals(_owners[path], shot);
    }

    private static string WithoutExtension(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
}
