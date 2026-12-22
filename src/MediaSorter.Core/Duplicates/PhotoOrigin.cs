namespace MediaSorter.Core.Duplicates;

public enum PhotoOrigin
{
    Unknown,
    Camera,
    PartialCameraInfo,
    Edited,
    Upscaled,
    Converted,
    WhatsApp
}

public static class PhotoOriginText
{
    public static string Describe(this PhotoOrigin origin) => origin switch
    {
        PhotoOrigin.Camera => "complete camera data",
        PhotoOrigin.PartialCameraInfo => "incomplete camera data",
        PhotoOrigin.Edited => "edited later",
        PhotoOrigin.Upscaled => "upscaled",
        PhotoOrigin.Converted => "saved again by a program",
        PhotoOrigin.WhatsApp => "WhatsApp copy",
        _ => "no camera data"
    };
}
