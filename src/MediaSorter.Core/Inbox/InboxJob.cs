using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Inbox;

public sealed record InboxJob(string Inbox, string TargetRoot)
{
    public FileNaming? Naming { get; init; }
    public bool CityFolders { get; init; }
    public string Template => CityFolders ? LayoutTemplate.WithCity(LayoutTemplate.KindFirst) : LayoutTemplate.KindFirst;
    public IReadOnlySet<ClutterKind> SetAside { get; init; } = new HashSet<ClutterKind>();

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Inbox) || string.IsNullOrWhiteSpace(TargetRoot))
            return "Choose both folders.";
        if (!Path.IsPathFullyQualified(Inbox) || !Path.IsPathFullyQualified(TargetRoot))
            return "Use full folder paths.";
        if (!Directory.Exists(Inbox))
            return "The inbox folder can't be reached.";
        if (!Directory.Exists(TargetRoot))
            return "The Gallery location can't be reached.";

        var inbox = WithSeparator(Inbox);
        var target = WithSeparator(TargetRoot);
        if (Path.GetPathRoot(inbox) == inbox)
            return "A whole drive can't be the inbox. Choose a folder in it.";
        if (IsInside(target, inbox))
            return "The Gallery can't be inside the inbox.";
        if (ManagedFolders.Any(f => IsInside(inbox, WithSeparator(Path.Combine(TargetRoot, f)))))
            return "The inbox can't be inside the Gallery itself.";
        if (ProtectedFolders().Any(f => IsInside(WithSeparator(f), inbox))
            || SystemFolders().Any(f => IsInside(inbox, WithSeparator(f))))
            return "This folder belongs to the system or your user account. Choose or make a separate one.";
        return null;
    }

    private static readonly string[] ManagedFolders =
        ["Gallery", "Broken", "Other", "Junk", Planner.StateFolder, Planner.RecoveredFolder, Planner.DuplicatesFolder, Planner.SetAsideFolder, Planner.PeopleFolder];

    private static readonly string[] UnixSystemFolders =
        ["/bin", "/boot", "/dev", "/etc", "/lib", "/proc", "/sbin", "/sys", "/usr", "/Applications", "/Library", "/System"];

    private static IEnumerable<string> ProtectedFolders() =>
        SystemFolders().Append(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).Where(f => f.Length > 0);

    private static IEnumerable<string> SystemFolders() => OperatingSystem.IsWindows() ? WindowsSystemFolders() : UnixSystemFolders;

    private static IEnumerable<string> WindowsSystemFolders() => new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData
    }.Select(Environment.GetFolderPath).Where(f => f.Length > 0);

    private static bool IsInside(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    private static string WithSeparator(string path)
    {
        var full = Path.GetFullPath(path);
        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }
}
