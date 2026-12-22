namespace MediaSorter.Core.Tests;

public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("mediasorter-tests-").FullName;

    public string At(params string[] parts) => Path.Combine([Root, .. parts]);

    public string Folder(params string[] parts) => Directory.CreateDirectory(At(parts)).FullName;

    public string Write(string relativePath, byte[] content, DateTime? modified = null)
    {
        var path = At(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        if (modified is { } at)
        {
            File.SetCreationTime(path, at);
            File.SetLastWriteTime(path, at);
        }
        return path;
    }

    public IReadOnlyDictionary<string, string> Snapshot(params string[] parts) =>
        Directory.EnumerateFiles(At(parts), "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(".mediasorter", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(Root, f).Replace('\\', '/'), f => Convert.ToHexString(File.ReadAllBytes(f)));

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
