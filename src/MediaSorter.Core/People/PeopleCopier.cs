using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

public sealed record PersonCopy(string Folder, int AlreadyThere, ExecutionResult Result);

public static class PeopleCopier
{
    private static readonly char[] NeverInNames = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })];

    public static string FolderFor(string name, string targetRoot) => Path.Combine(Path.GetFullPath(targetRoot), Planner.PeopleFolder, SafeName(name));

    public static async Task<PersonCopy> CopyAsync(Person person, string targetRoot, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (!person.IsNamed)
            throw new ArgumentException("Name this person first.");
        var folder = FolderFor(person.Name, targetRoot);
        var present = Present(folder);
        var copies = person.Files.Where(f => !present.Contains((f.Size, f.ModifiedTicks))).Select(f => new PendingCopy(f.Path, Path.Combine(folder, Path.GetFileName(f.Path)), f.Type)).ToList();
        var result = await Executor.CopyJournaledAsync(copies, targetRoot, "people", progress, ct).ConfigureAwait(false);
        return new PersonCopy(folder, person.Files.Count - copies.Count, result);
    }

    private static HashSet<(long Size, long ModifiedTicks)> Present(string folder) => !Directory.Exists(folder) ? [] :
        new DirectoryInfo(folder).EnumerateFiles().Select(f => (f.Length, f.LastWriteTimeUtc.Ticks)).ToHashSet();

    private static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => char.IsControl(c) || NeverInNames.Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        return safe.Length == 0 || ReservedNames.Contains(safe, StringComparer.OrdinalIgnoreCase) ? $"{safe}_" : safe;
    }
}
