using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Skips;

public static class MediaNames
{
    private static readonly HashSet<string> NotDetectedYet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jxl", ".jp2", ".j2k", ".jpf", ".jpx", ".psd", ".psb", ".tga", ".exr", ".hdr", ".dds", ".heics", ".heifs", ".apng",
        ".x3f", ".iiq", ".mrw", ".dcr", ".gpr", ".rwl", ".mef", ".mos", ".fff", ".crw", ".insp", ".cap",
        ".insv", ".mxf", ".rm", ".rmvb", ".ogv", ".divx", ".dv", ".mod", ".tod", ".f4v", ".m2v", ".m1v", ".mpe", ".mpv", ".m4p",
        ".h264", ".264", ".hevc", ".h265", ".265", ".braw", ".r3d", ".wtv", ".amv", ".y4m", ".dvr-ms"
    };

    public static string? ExtensionOf(string path) =>
        Path.GetExtension(path) is var extension && (FileTypeDetector.HasMediaExtension(path) || NotDetectedYet.Contains(extension))
            ? extension.ToLowerInvariant()
            : null;

    public static bool LooksLikeMedia(string path) => ExtensionOf(path) is not null;
}
