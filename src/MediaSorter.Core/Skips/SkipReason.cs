using System.Text.Json.Serialization;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Skips;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkipReason
{
    Unexpected,
    NoPermission,
    InUse,
    Missing,
    CannotRead,
    CannotWrite,
    DiskFull,
    PathTooLong,
    Changed,
    KeptOriginalChanged,
    NotIdentical,
    CopyDiffers,
    UnknownFormat,
    PictureUnreadable,
    NeedsFfmpeg,
    Link,
    OnlineOnly,
    NothingUsable,
    NearlyBlank,
    Empty
}

public sealed class SkipException(SkipReason reason) : IOException(reason.Describe())
{
    public SkipReason Reason { get; } = reason;
}

public static class SkipReasons
{
    private const int WindowsSharingViolation = 32;
    private const int WindowsLockViolation = 33;
    private const int WindowsHandleDiskFull = 39;
    private const int WindowsDiskFull = 112;
    private const int UnixNoSpace = 28;
    private const int LinuxWouldBlock = 11;
    private const int MacWouldBlock = 35;

    public static string Describe(this SkipReason reason) => reason switch
    {
        SkipReason.NoPermission => "the system doesn't allow access",
        SkipReason.InUse => "in use by another program",
        SkipReason.Missing => "no longer there",
        SkipReason.CannotRead => "reading from the disk failed",
        SkipReason.CannotWrite => "writing to the disk failed",
        SkipReason.DiskFull => "the disk is full",
        SkipReason.PathTooLong => "the folder path is too long",
        SkipReason.Changed => "something changed in the meantime; check again",
        SkipReason.KeptOriginalChanged => "the original is gone or has changed, so the copy was kept",
        SkipReason.NotIdentical => "no longer identical to the kept copy; check again",
        SkipReason.CopyDiffers => "the copy did not match the original, so the original was kept",
        SkipReason.UnknownFormat => "the content is not a photo or video format MediaSorter knows",
        SkipReason.PictureUnreadable => "the picture could not be read",
        SkipReason.NeedsFfmpeg => $"this needs ffmpeg, which is not installed ({FfmpegTools.InstallCommand})",
        SkipReason.Link => "links to another place are not followed",
        SkipReason.OnlineOnly => "only online; download first",
        SkipReason.NothingUsable => "nothing usable was found inside",
        SkipReason.NearlyBlank => "the picture is nearly blank",
        SkipReason.Empty => "the file is empty",
        _ => "something unexpected went wrong"
    };

    public static SkipReason Of(Exception error) => error switch
    {
        SkipException skip => skip.Reason,
        UnauthorizedAccessException => SkipReason.NoPermission,
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => SkipReason.Missing,
        PathTooLongException => SkipReason.PathTooLong,
        IOException io when IsInUse(io) => SkipReason.InUse,
        IOException io when IsDiskFull(io) => SkipReason.DiskFull,
        IOException => SkipReason.CannotRead,
        _ => SkipReason.Unexpected
    };

    private static bool IsInUse(IOException error) => OperatingSystem.IsWindows()
        ? (error.HResult & 0xFFFF) is WindowsSharingViolation or WindowsLockViolation
        : error.HResult == (OperatingSystem.IsMacOS() ? MacWouldBlock : LinuxWouldBlock);

    private static bool IsDiskFull(IOException error) => OperatingSystem.IsWindows()
        ? (error.HResult & 0xFFFF) is WindowsDiskFull or WindowsHandleDiskFull
        : error.HResult == UnixNoSpace;
}
