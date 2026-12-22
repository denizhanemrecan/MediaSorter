namespace MediaSorter.Core.Tools;

public static class AppFolder
{
    public static string Path { get; } = Environment.GetEnvironmentVariable("MEDIASORTER_DATA") is { Length: > 0 } chosen ? chosen : System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "MediaSorter");
}
