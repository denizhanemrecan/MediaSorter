using MediaSorter.Core.Analysis;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class FfmpegTests
{
    [Fact]
    public void Finds_ffmpeg_in_a_chosen_folder()
    {
        using var temp = new TempFolder();
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var ffmpeg = temp.Write("ffmpeg" + suffix, []);
        temp.Write("ffprobe" + suffix, []);

        Assert.Equal(ffmpeg, FfmpegTools.Locate(temp.Root)?.Ffmpeg);
    }

    [FfmpegFact]
    public async Task Whole_photo_passes_and_damaged_photo_fails()
    {
        using var temp = new TempFolder();
        var png = SampleMedia.Png();
        var whole = temp.Write("holiday%03d.png", png);
        png.AsSpan(png.Length / 2, 200).Clear();
        var damaged = temp.Write("damaged.png", png);

        Assert.False((await CheckAsync(whole)).IsBroken);
        Assert.True((await CheckAsync(damaged)).IsBroken);
    }

    private static Task<HealthReport> CheckAsync(string path) =>
        HealthChecker.CheckAsync(path, FileTypeDetector.Detect(path), new VerifyOptions(FfmpegTools.Locate(), true, true), CancellationToken.None);
}
