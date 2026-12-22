namespace MediaSorter.Core.Analysis;

public enum FormatFeature
{
    CaptureDate,
    Location,
    MissingEnd,
    Damage,
    Preview,
    Recovery
}

public static class FormatLimits
{
    private sealed record Limit(string Text, params FormatFeature[] Lacks);

    private static readonly Limit Raw = new("RAW: a missing end is noticed and the built-in preview can be saved. Damage inside the raw picture data can't be noticed or repaired.", FormatFeature.Damage);

    private static readonly Dictionary<string, Limit> Limits = new()
    {
        ["RAW"] = Raw,
        ["CR3"] = Raw,
        ["JXL"] = new("JPEG XL: a damaged picture can't be repaired. Previews need an ffmpeg with JPEG XL support.", FormatFeature.Recovery),
        ["BMP"] = new("BMP has no field for a capture date or location, and damage inside the picture can't be noticed. The date comes from the file name or the file itself.",
            FormatFeature.CaptureDate, FormatFeature.Location, FormatFeature.Damage),
        ["GIF"] = new("GIF has no field for a capture date or location. The date comes from the file name or the file itself.", FormatFeature.CaptureDate, FormatFeature.Location),
        ["AVI"] = new("AVI has no field for a location, and small damage inside the video can go unnoticed.", FormatFeature.Location, FormatFeature.Damage),
        ["MPEG-PS"] = new("MPEG has no field for a recording date or location, and a missing end or small damage can go unnoticed. The date comes from the file name or the file itself.",
            FormatFeature.CaptureDate, FormatFeature.Location, FormatFeature.MissingEnd, FormatFeature.Damage),
        ["MPEG-TS"] = new("Camcorder files have no field for a location, and a missing end can go unnoticed.", FormatFeature.Location, FormatFeature.MissingEnd),
        ["M2TS"] = new("Camcorder files have no field for a location, and a missing end can go unnoticed.", FormatFeature.Location, FormatFeature.MissingEnd),
        ["FLV"] = new("FLV does not record its length, so a missing end can go unnoticed.", FormatFeature.MissingEnd)
    };

    public static string Describe(this FileType type) => Limits.GetValueOrDefault(type.Format)?.Text ?? "";

    public static bool Lacks(string format, FormatFeature feature) => Limits.GetValueOrDefault(format)?.Lacks.Contains(feature) ?? false;
}
