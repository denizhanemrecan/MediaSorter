using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class VideoDuplicateTests
{
    private const string Scene = "testsrc2=size=640x360:rate=30:duration=8";
    private const string OtherScene = "mandelbrot=size=640x360:rate=30";
    private static readonly string[] CameraTags = ["-metadata", "com.apple.quicktime.make=Apple", "-metadata", "com.apple.quicktime.model=iPhone 13", "-metadata", "creation_time=2023-02-26T09:39:33Z", "-movflags", "use_metadata_tags", "-fflags", "+bitexact", "-flags:v", "+bitexact"];

    private readonly FfmpegTools _ffmpeg = FfmpegTools.Locate()!;

    [FfmpegFact]
    public async Task A_shrunk_copy_is_found_and_a_trimmed_or_other_video_is_not()
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("IMG_0001.mov"));
        await RunAsync("-i", temp.At("IMG_0001.mov"), "-vf", "scale=320:180", "-c:v", "mpeg4", "-b:v", "150k", "-c:a", "aac", "-b:a", "32k", "-map_metadata", "-1", "-fflags", "+bitexact", "-flags:v", "+bitexact", temp.At("VID-20230226-WA0001.mp4"));
        await RunAsync("-i", temp.At("IMG_0001.mov"), "-t", "4", "-c", "copy", temp.At("trimmed.mp4"));
        await RunAsync("-f", "lavfi", "-i", OtherScene, "-t", "6", "-c:v", "mpeg4", "-q:v", "4", temp.At("other.mp4"));

        var report = await FindAsync(temp);

        Assert.Empty(report.SamePixels);
        var group = Assert.Single(report.Similar);
        Assert.Equal("IMG_0001.mov", Path.GetFileName(group.Keep.Path));
        Assert.True(group.Verdict!.IsStrong);
        var shrunk = Assert.Single(group.Extras);
        Assert.Equal("VID-20230226-WA0001.mp4", Path.GetFileName(shrunk.Path));
        Assert.Equal(PhotoOrigin.WhatsApp, shrunk.Origin);
        Assert.Contains("fewer pixels (320×180 instead of 640×360)", SizeReason.Explain(shrunk, group.Keep, group.Kind).Summary);
    }

    [FfmpegTheory]
    [InlineData("0.2", 1)]
    [InlineData("0.5", 0)]
    public async Task A_slightly_shorter_video_is_never_the_one_to_keep(string missingSeconds, int listed)
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("made.mov"), "8");
        await RunAsync("-i", temp.At("made.mov"), "-vf", "scale=320:180", "-c:v", "mpeg4", "-q:v", "8", "-c:a", "aac", "-map_metadata", "-1", temp.At("small but whole.mp4"));
        var end = (8 - double.Parse(missingSeconds, System.Globalization.CultureInfo.InvariantCulture)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await MakeOriginalAsync(temp.At("large but cut.mov"), end);
        File.Delete(temp.At("made.mov"));

        var report = await FindAsync(temp);
        Assert.Empty(report.SamePixels);
        Assert.Equal(listed, report.Similar.Count);
        foreach (var group in report.Similar)
        {
            Assert.Equal("small but whole.mp4", Path.GetFileName(group.Keep.Path));
            Assert.False(group.Verdict!.IsStrong);
            Assert.Contains($"It is {double.Parse(missingSeconds, System.Globalization.CultureInfo.InvariantCulture):N1} s shorter", SizeReason.Explain(Assert.Single(group.Extras), group.Keep, group.Kind).Summary);
            var swapped = SizeReason.Explain(group.Keep, group.Extras[0], group.Kind).Summary;
            Assert.Contains("s longer", swapped);
        }
    }

    [FfmpegFact]
    public async Task Another_container_with_the_same_streams_is_the_same_content()
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("a.mov"));
        await RunAsync("-i", temp.At("a.mov"), "-map", "0", "-c", "copy", temp.At("a.mkv"));

        var report = await FindAsync(temp);

        Assert.True(report.SamePixels.Count == 1, await FormatSamples.DescribeStreamsAsync(temp.At("a.mov"), temp.At("a.mkv")));
        Assert.Empty(report.Similar);
        var group = report.SamePixels[0];
        Assert.Equal("a.mov", Path.GetFileName(group.Keep.Path));
        Assert.Single(group.Extras);
    }

    [FfmpegFact]
    public async Task Lower_bit_rate_and_missing_sound_are_named()
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("a.mov"));
        await RunAsync("-i", temp.At("a.mov"), "-an", "-c:v", "mpeg4", "-q:v", "20", temp.At("b.mp4"));

        var group = Assert.Single((await FindAsync(temp)).Similar);

        var summary = SizeReason.Explain(Assert.Single(group.Extras), group.Keep, group.Kind).Summary;
        Assert.Contains("compressed more", summary);
        Assert.Contains("no sound", summary);
    }

    [FfmpegTheory]
    [InlineData("avi", "mpeg4")]
    [InlineData("webm", "libvpx-vp9")]
    [InlineData("wmv", "wmv2")]
    [InlineData("flv", "flv")]
    [InlineData("mpg", "mpeg2video")]
    [InlineData("ts", "mpeg2video")]
    [InlineData("m2ts", "mpeg2video")]
    [InlineData("3gp", "mpeg4")]
    [InlineData("m4v", "mpeg4")]
    [InlineData("gif", "gif")]
    public async Task Every_video_format_is_compared(string extension, string codec)
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("a.mov"));
        string[] quality = codec switch { "gif" => ["-r", "10"], "libvpx-vp9" => ["-b:v", "600k", "-deadline", "realtime", "-cpu-used", "8"], _ => ["-q:v", "6"] };
        await RunAsync(["-i", temp.At("a.mov"), "-an", "-c:v", codec, .. quality, temp.At($"b.{extension}")]);

        var report = await FindAsync(temp);

        Assert.Empty(report.OnlyCheckedForIdentical);
        Assert.Single(Assert.Single(report.Similar).Extras);
    }

    [FfmpegFact]
    public async Task A_copy_with_a_missing_end_is_never_the_one_to_keep()
    {
        using var temp = new TempFolder();
        await MakeOriginalAsync(temp.At("whole.mov"));
        await RunAsync("-i", temp.At("whole.mov"), "-c", "copy", "-movflags", "faststart", temp.At("cut.mov"));
        var bytes = File.ReadAllBytes(temp.At("cut.mov"));
        File.WriteAllBytes(temp.At("cut.mov"), bytes[..(bytes.Length / 2)]);

        var report = await FindAsync(temp);

        Assert.DoesNotContain(report.Similar.Concat(report.SamePixels), g => Path.GetFileName(g.Keep.Path) == "cut.mov");
    }

    private Task MakeOriginalAsync(string path, string seconds = "6") =>
        RunAsync(["-f", "lavfi", "-i", Scene, "-f", "lavfi", "-i", "sine=frequency=440:duration=8", "-t", seconds, "-c:v", "mpeg4", "-q:v", "3", "-c:a", "aac", .. CameraTags, path]);

    private async Task RunAsync(params string[] args)
    {
        var result = await _ffmpeg.RunFfmpegAsync(["-v", "error", .. args], CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    private static Task<DuplicateReport> FindAsync(TempFolder temp) =>
        DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [temp.Root], TargetRoot = temp.Root }, null, CancellationToken.None);
}
