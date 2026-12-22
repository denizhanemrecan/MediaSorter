namespace MediaSorter.Core.Tools;

internal static class ImageOrientation
{
    public static string? Filter(int orientation) => orientation switch
    {
        2 => "hflip",
        3 => "hflip,vflip",
        4 => "vflip",
        5 => "transpose=0",
        6 => "transpose=1",
        7 => "transpose=3",
        8 => "transpose=2",
        _ => null
    };
}
