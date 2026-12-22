using System.Globalization;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class DuplicateFormatTests
{
    public static TheoryData<string> Extensions => new(FileTypeDetector.KnownExtensions.Select(e => e[1..]).Order(StringComparer.Ordinal));

    private static async Task<bool> FfmpegIsOlderThanAsync(int major)
    {
        var banner = (await FfmpegTools.Locate()!.RunFfmpegAsync(["-version"], CancellationToken.None)).StdOut;
        return Regex.Match(banner, @"version n?(\d+)\.") is { Success: true } version && int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture) < major;
    }

    [FfmpegTheory]
    [MemberData(nameof(Extensions))]
    public async Task Every_format_goes_through_every_step(string extension)
    {
        using var temp = new TempFolder();
        var samples = new FormatSamples(temp);
        var (format, sample) = FormatSamples.For(extension);
        var folder = temp.Folder("media");
        string whole = temp.At("media", $"whole.{extension}"), same = temp.At("media", $"other info.{extension}"), copy = temp.At("media", $"whole copy.{extension}"), small = temp.At("media", $"small.{extension}");
        bool isVideo = FormatSamples.IsVideo(sample);
        await MakeAsync(whole, half: false);
        await MakeAsync(small, half: true);
        File.Copy(whole, copy);
        var type = FileTypeDetector.Detect(whole);
        File.WriteAllBytes(same, FormatSamples.WithOtherInfo(sample, File.ReadAllBytes(whole)));

        Assert.Equal(format, type.Format);
        Assert.True(FileTypeDetector.ExtensionMatches(whole, type));
        var report = await DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [folder], TargetRoot = folder }, null, CancellationToken.None);

        if (format == "HEIC" && await FfmpegIsOlderThanAsync(7))
        {
            Assert.Equal(3, report.Skipped.Count(s => s.Format == format && s.Reason == SkipReason.PictureUnreadable));
            Assert.Single(report.Exact);
            return;
        }
        Assert.Empty(report.Skipped);
        var exact = Assert.Single(report.Exact);
        Assert.Equal(copy, Assert.Single(exact.Extras).Path);
        Assert.True(report.SamePixels.Count == 1, isVideo ? await FormatSamples.DescribeStreamsAsync(whole, same) : extension);
        var sameContent = report.SamePixels[0];
        Assert.Equal([same, whole], sameContent.Extras.Append(sameContent.Keep).Select(f => f.Path).Order(StringComparer.Ordinal));
        var similar = Assert.Single(report.Similar);
        Assert.Equal(small, Assert.Single(similar.Extras).Path);
        Assert.NotNull(similar.Verdict);

        var files = similar.Extras.Append(similar.Keep).ToList();
        Assert.All(files, f => Assert.True(isVideo ? f.Video is not null : f.Makeup is not null, f.Path));
        Assert.Contains("fewer pixels", SizeReason.Explain(similar.Extras[0], similar.Keep, similar.Kind).Summary);
        Assert.Contains("the same", SizeReason.Explain(sameContent.Extras[0], sameContent.Keep, sameContent.Kind).Summary);

        var moved = await DuplicateMover.MoveAsync(exact.Moves.ToList(), folder, null, CancellationToken.None);
        Assert.Equal((1, 0), (moved.Succeeded, moved.Failed));
        var deleted = await DuplicateDeleter.DeleteAsync(similar.Moves.ToList(), similar.Kind, folder, null, CancellationToken.None);
        Assert.Equal(1, deleted.Deleted);
        Assert.Equal((true, false, false), (File.Exists(whole), File.Exists(copy), File.Exists(small)));

        async Task MakeAsync(string path, bool half)
        {
            var made = temp.At($"made.{sample}");
            await (isVideo ? samples.VideoAsync(sample, made, half) : samples.PhotoAsync(sample, made, half));
            File.Move(made, path);
        }
    }
}
