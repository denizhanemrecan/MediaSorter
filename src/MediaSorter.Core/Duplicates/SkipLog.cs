using System.Collections.Concurrent;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

internal sealed class SkipLog
{
    private readonly ConcurrentDictionary<string, SkippedFile> _byPath = new(PathRules.Comparer);

    public void Add(SkippedFile file) => _byPath.TryAdd(file.Path, file);

    public IReadOnlyList<SkippedFile> ToList() => _byPath.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
}
