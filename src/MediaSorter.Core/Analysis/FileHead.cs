namespace MediaSorter.Core.Analysis;

internal static class FileHead
{
    public static byte[] Read(string path, int maxBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
        var head = new byte[(int)Math.Min(file.Length, maxBytes)];
        int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return read == head.Length ? head : head[..read];
    }
}
