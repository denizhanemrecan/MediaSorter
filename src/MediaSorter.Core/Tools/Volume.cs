namespace MediaSorter.Core.Tools;

internal static class Volume
{
    public static bool IsShared(string a, string b)
    {
        if (OperatingSystem.IsWindows())
            return PathRules.Comparer.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)));

        var mounts = DriveInfo.GetDrives().Select(d => d.Name).ToList();
        return MountOf(ResolveFolderLinks(a), mounts) == MountOf(ResolveFolderLinks(b), mounts);
    }

    internal static string MountOf(string path, IEnumerable<string> mounts) =>
        mounts.Where(m => Contains(m, path)).MaxBy(m => m.Length) ?? "/";

    private static bool Contains(string mount, string path) =>
        path == mount || path.StartsWith(mount.EndsWith('/') ? mount : mount + '/', StringComparison.Ordinal);

    private static string ResolveFolderLinks(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var segment in full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, segment);
            current = Directory.Exists(next) ? new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next : next;
        }
        return current;
    }
}
