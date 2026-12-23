using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class CliTests
{
    [Fact]
    public async Task Sorts_and_undoes_from_the_command_line()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Png());
        temp.Write("in/IMG_20230714_120000.png", SampleMedia.Png(seed: 2));
        var before = temp.Snapshot("in");

        await RunAsync("run", "--source", temp.At("in"), "--target", temp.At("out"), "--move");
        Assert.Empty(temp.Snapshot("in"));
        Assert.Contains("out/Gallery/2023/Photos/07 July/IMG_20230714_120000.png", temp.Snapshot("out").Keys);

        await RunAsync("undo", "--target", temp.At("out"));
        Assert.Equal(before, temp.Snapshot("in"));
    }

    [Fact]
    public async Task Imports_a_card_from_the_command_line()
    {
        using var temp = new TempFolder();
        temp.Write("card/DCIM/IMG_20230714_120000.png", SampleMedia.Png());

        await RunAsync("import", "--from", temp.At("card"), "--target", temp.At("out"), "--dry-run");
        Assert.False(Directory.Exists(temp.At("out", "Gallery")));

        await RunAsync("import", "--from", temp.At("card"), "--target", temp.At("out"));
        Assert.Contains("out/Gallery/Photos/2023/07 July/IMG_20230714_120000.png", temp.Snapshot("out").Keys);
        Assert.Single(temp.Snapshot("card"));
    }

    [Fact]
    public async Task Names_files_by_date_from_the_command_line()
    {
        using var temp = new TempFolder();
        temp.Write("in/IMG_20230714_120000.png", SampleMedia.Png());

        await RunAsync("run", "--source", temp.At("in"), "--target", temp.At("out"), "--rename", "year", "--name-text", "Trip", "--no-time");

        Assert.Equal("out/Gallery/2023/Photos/07 July/Trip 2023-07-14.png", Assert.Single(temp.Snapshot("out")).Key);
    }

    [Fact]
    public async Task Sorts_into_city_folders_from_the_command_line()
    {
        using var temp = new TempFolder();
        temp.Write("in/20190705_132030.mp4", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.mp4")));

        await RunAsync("run", "--source", temp.At("in"), "--target", temp.At("out"), "--no-video-verify", "--cities", "--move");

        Assert.Equal("out/Gallery/2019/Videos/07 July/Istanbul/20190705_132030.mp4", Assert.Single(temp.Snapshot("out")).Key);
        Assert.Empty(temp.Snapshot("in"));
    }

    [Fact]
    public async Task Tells_why_files_were_skipped_and_prints_a_report_only_when_asked()
    {
        using var temp = new TempFolder();
        temp.Write("in/Private trip.psd", "not known here"u8.ToArray());

        var plain = await RunAsync("plan", "--source", temp.At("in"), "--target", temp.At("out"));
        Assert.Contains("not a photo or video format MediaSorter knows", plain.StdErr);
        Assert.Contains("Private trip.psd", plain.StdErr);
        Assert.DoesNotContain("issues/new", plain.StdOut);

        var reported = await RunAsync("plan", "--source", temp.At("in"), "--target", temp.At("out"), "--report");
        var report = reported.StdOut[reported.StdOut.IndexOf("report, not sent", StringComparison.Ordinal)..];
        Assert.Contains("issues/new", report);
        Assert.Contains(".psd", report);
        Assert.DoesNotContain("Private", report);
    }

    private static async Task<ProcessResult> RunAsync(params string[] args)
    {
        var cli = Path.Combine(AppContext.BaseDirectory, "mediasorter.dll");
        var result = await ProcessRunner.RunAsync("dotnet", [cli, .. args], null, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdOut + result.StdErr);
        return result;
    }
}
