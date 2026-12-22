namespace MediaSorter.Core.Analysis;

public enum Defect
{
    None,
    WrongExtension,
    Corrupt,
    Concatenated,
    Filled,
    Noise,
    HiddenJpeg
}

public static class DefectText
{
    public static string Describe(this Defect defect) => defect switch
    {
        Defect.WrongExtension => "wrong extension",
        Defect.Corrupt => "corrupt",
        Defect.Concatenated => "mixed (two files glued)",
        Defect.Filled => "zero-filled",
        Defect.Noise => "noise",
        Defect.HiddenJpeg => "hidden JPEGs",
        _ => ""
    };
}
