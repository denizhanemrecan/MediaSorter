using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        bool required = Environment.GetEnvironmentVariable("MEDIASORTER_REQUIRE_FFMPEG") == "1";
        if (!required && FfmpegTools.Locate() is null)
            Skip = "ffmpeg is not installed";
    }
}

public sealed class FfmpegTheoryAttribute : TheoryAttribute
{
    public FfmpegTheoryAttribute() => Skip = new FfmpegFactAttribute().Skip;
}

public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "needs Linux";
    }
}

public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "needs Linux or macOS";
    }
}
