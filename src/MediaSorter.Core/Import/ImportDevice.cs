namespace MediaSorter.Core.Import;

public sealed record ImportDevice(string Root, string Name)
{
    private const string CameraFolder = "DCIM";

    private static readonly string[] CameraFolders =
    [
        CameraFolder, "MP_ROOT", "SD_VIDEO", "CONTENTS",
        Path.Combine("PRIVATE", "M4ROOT", "CLIP"),
        Path.Combine("PRIVATE", "AVCHD", "BDMV", "STREAM"),
        Path.Combine("AVCHD", "BDMV", "STREAM")
    ];

    private static readonly string[] MediaFolders = [.. CameraFolders, "Pictures", "Movies"];

    private static readonly string[] UnixMountFolders = ["/media/", "/run/media/", "/mnt/", "/Volumes/"];
    private static readonly string[] CompanionExtensions = [".thm", ".lrv", ".lrf"];

    public static ImportDevice At(string folder)
    {
        var root = Path.GetFullPath(folder);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        return new ImportDevice(root, name.Length > 0 ? name : root);
    }

    public static IReadOnlyList<ImportDevice> FindConnected()
    {
        var found = new List<ImportDevice>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (CanBeCard(drive.Name, drive.DriveType) && drive.IsReady && HasCameraFolder(drive.Name))
                    found.Add(new ImportDevice(drive.Name, NameOf(drive)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return found;
    }

    public IEnumerable<FileInfo> EnumerateFiles(CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>(StartFolders());
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.StartsWith('.'))
                    continue;
                if (entry is DirectoryInfo sub)
                    pending.Push(sub);
                else if (entry is FileInfo file && !CompanionExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                    yield return file;
            }
        }
    }

    internal static bool CanBeCard(string root, DriveType type) => OperatingSystem.IsWindows()
        ? type == DriveType.Removable
        : UnixMountFolders.Any(f => root.StartsWith(f, StringComparison.Ordinal));

    private static bool HasCameraFolder(string root) => CameraFolders.Any(f => Directory.Exists(Path.Combine(root, f)));

    private IEnumerable<DirectoryInfo> StartFolders() => HasCameraFolder(Root)
        ? MediaFolders.Select(f => new DirectoryInfo(Path.Combine(Root, f))).Where(f => f.Exists)
        : [new DirectoryInfo(Root)];

    private static string NameOf(DriveInfo drive)
    {
        if (!OperatingSystem.IsWindows())
            return At(drive.Name).Name;
        var letter = Path.TrimEndingDirectorySeparator(drive.Name).TrimEnd('\\');
        return drive.VolumeLabel is { Length: > 0 } label ? $"{label} ({letter})" : $"Card ({letter})";
    }
}
