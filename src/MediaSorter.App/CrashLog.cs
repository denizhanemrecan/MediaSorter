using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public static class CrashLog
{
    public static string Directory { get; } = Path.Combine(AppFolder.Path, "logs");

    public static string Write(Exception ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var path = Path.Combine(Directory, $"error-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, ex.ToString());
            return path;
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }
}
