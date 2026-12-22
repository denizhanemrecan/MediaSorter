using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;

namespace MediaSorter.Core.Tests;

public class DuplicateFormatTests
{
    public static TheoryData<string> Extensions => new(FormatSamples.Photos.Keys.Concat(FormatSamples.Videos.Keys));

    [FfmpegTheory]
    [MemberData(nameof(Extensions))]
    public async Task Every_format_goes_through_every_step(string extension)
    {
        using var temp = new TempFolder();
        var samples = new FormatSamples(temp);
        bool isVideo = FormatSamples.Videos.TryGetValue(extension, out var format);
        format ??= FormatSamples.Photos[extension];
        var folder = temp.Folder("media");
        string whole = temp.At("media", $"whole.{extension}"), same = temp.At("media", $"other info.{extension}"), copy = temp.At("media", $"whole copy.{extension}"), small = temp.At("media", $"small.{extension}");
        await MakeAsync(whole, half: false);
        await MakeAsync(small, half: true);
        File.Copy(whole, copy);
        File.WriteAllBytes(same, FormatSamples.WithOtherInfo(extension, File.ReadAllBytes(whole)));

        Assert.Equal(format, FileTypeDetector.Detect(whole).Format);
        var report = await DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [folder], TargetRoot = folder }, null, CancellationToken.None);

        Assert.Empty(report.OnlyCheckedForIdentical);
        var exact = Assert.Single(report.Exact);
        Assert.Equal(copy, Assert.Single(exact.Extras).Path);
        var sameContent = Assert.Single(report.SamePixels);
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

        Task MakeAsync(string path, bool half) => isVideo ? samples.VideoAsync(extension, path, half) : samples.PhotoAsync(extension, path, half);
    }
}
