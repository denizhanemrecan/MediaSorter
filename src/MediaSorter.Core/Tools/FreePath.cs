namespace MediaSorter.Core.Tools;

public static class FreePath
{
    public static string For(string desired)
    {
        var dir = Path.GetDirectoryName(desired)!;
        var stem = Path.GetFileNameWithoutExtension(desired);
        var ext = Path.GetExtension(desired);
        var candidate = desired;
        for (int n = 1; File.Exists(candidate); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        return candidate;
    }
}
