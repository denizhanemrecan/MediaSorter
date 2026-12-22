using MediaSorter.Core.Recovery;

namespace MediaSorter.Core.Analysis;

internal static class MovieHeader
{
    private const long MaxBytes = 32L * 1024 * 1024;

    public static byte[] Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (IsoBmff.ReadTopLevel(file).FirstOrDefault(b => b.Type == "moov") is not { } header || header.Size > MaxBytes)
            return [];
        var data = new byte[header.Size];
        file.Position = header.Offset;
        file.ReadExactly(data);
        return data;
    }
}
