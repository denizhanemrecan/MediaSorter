using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class DuplicateTests
{
    [Fact]
    public async Task Finds_identical_files_and_keeps_the_original_name()
    {
        using var temp = new TempFolder();
        temp.Write("in/a (1).jpg", SampleMedia.Jpeg(), new DateTime(2020, 1, 1));
        temp.Write("in/a.jpg", SampleMedia.Jpeg(), new DateTime(2021, 1, 1));
        temp.Write("in/other.jpg", SampleMedia.Jpeg(seed: 2));

        var group = Assert.Single((await FindAsync(temp, similar: false)).Exact);

        Assert.Equal("a.jpg", Path.GetFileName(group.Keep.Path));
        Assert.Equal("a (1).jpg", Path.GetFileName(Assert.Single(group.Extras).Path));
    }

    [Fact]
    public async Task Large_files_that_differ_only_in_the_middle_are_not_identical()
    {
        using var temp = new TempFolder();
        byte[] content = [.. SampleMedia.Jpeg(), .. new byte[300_000]];
        temp.Write("in/a.jpg", content);
        content[150_000] = 1;
        temp.Write("in/b.jpg", content);

        Assert.Empty((await FindAsync(temp, similar: false)).Exact);
    }

    [FfmpegFact]
    public async Task Finds_photos_with_equal_pixels_but_different_bytes()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Png());
        temp.Write("in/b.png", SampleMedia.Png(comment: "edited info"));
        temp.Write("in/c.png", SampleMedia.Png(inverted: true));

        var report = await FindAsync(temp, similar: true);

        Assert.Empty(report.Exact);
        Assert.Empty(report.Similar);
        var group = Assert.Single(report.SamePixels);
        Assert.Equal(["a.png", "b.png"], group.Extras.Append(group.Keep).Select(f => Path.GetFileName(f.Path)).Order());
    }

    [FfmpegFact]
    public async Task One_changed_pixel_is_similar_but_not_equal()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Png());
        temp.Write("in/b.png", SampleMedia.Png(changedPixel: true));

        var report = await FindAsync(temp, similar: true);

        Assert.Empty(report.SamePixels);
        Assert.Single(report.Similar);
    }

    [Fact]
    public async Task Moving_duplicates_can_be_undone()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg());
        temp.Write("in/deep/a.jpg", SampleMedia.Jpeg());
        var before = temp.Snapshot("in");
        var report = await FindAsync(temp, similar: false);

        var moved = await DuplicateMover.MoveAsync(report.Exact.SelectMany(g => g.Moves).ToList(), temp.At("in"), null, CancellationToken.None);
        Assert.Equal(1, moved.Succeeded);
        Assert.Single(temp.Snapshot("in"), f => f.Key.StartsWith("in/Duplicates/", StringComparison.Ordinal));

        await Executor.UndoAsync(moved.JournalPath, null, CancellationToken.None);
        Assert.Equal(before, temp.Snapshot("in"));
    }

    [Fact]
    public async Task A_duplicate_stays_when_the_kept_copy_has_changed()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg());
        temp.Write("in/b.jpg", SampleMedia.Jpeg());
        var group = Assert.Single((await FindAsync(temp, similar: false)).Exact);
        File.WriteAllBytes(group.Keep.Path, [1]);

        var moved = await DuplicateMover.MoveAsync(group.Moves.ToList(), temp.At("in"), null, CancellationToken.None);

        Assert.Equal(0, moved.Succeeded);
        Assert.Single(moved.Errors);
        Assert.True(File.Exists(group.Extras[0].Path));
    }

    [LinuxFact]
    public async Task Copies_that_differ_only_in_case_are_found_and_moved()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg());
        temp.Write("in/A.jpg", SampleMedia.Jpeg());
        var group = Assert.Single((await FindAsync(temp, similar: false)).Exact);

        var moved = await DuplicateMover.MoveAsync(group.Moves.ToList(), temp.At("in"), null, CancellationToken.None);

        Assert.Equal(1, moved.Succeeded);
        Assert.True(File.Exists(group.Keep.Path));
    }

    private static Task<DuplicateReport> FindAsync(TempFolder temp, bool similar) =>
        DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [temp.At("in")], TargetRoot = temp.At("in"), FindSimilar = similar }, null, CancellationToken.None);
}
