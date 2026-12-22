namespace MediaSorter.Core.Tools;

public sealed class RunLock : IDisposable
{
    private readonly FileStream _file;

    private RunLock(FileStream file) => _file = file;

    public static RunLock? TryAcquire(string stateDirectory, string name)
    {
        Directory.CreateDirectory(stateDirectory);
        try
        {
            return new RunLock(new FileStream(Path.Combine(stateDirectory, name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, OperatingSystem.IsWindows() ? FileOptions.DeleteOnClose : FileOptions.None));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static RunLock Acquire(string stateDirectory, string name) =>
        TryAcquire(stateDirectory, name) ?? throw new IOException("MediaSorter is already working in this folder. Try again in a moment.");

    public void Dispose() => _file.Dispose();
}
