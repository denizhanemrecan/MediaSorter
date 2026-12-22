using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class SortingTests
{
    private static readonly DateTime Taken = new(2021, 6, 15, 12, 0, 0);

    [Fact]
    public async Task Sorts_by_year_kind_and_month()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        temp.Write("in/deep/b.mp4", SampleMedia.Mp4(Taken));
        temp.Write("in/notes.txt", "hello"u8.ToArray());

        await SortAsync(temp);

        Assert.Equal(["out/Gallery/2021/Photos/06 June/a.jpg", "out/Gallery/2021/Videos/06 June/b.mp4"], temp.Snapshot("out").Keys.Order());
    }

    [Fact]
    public async Task Copying_leaves_the_originals_alone()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        var before = temp.Snapshot("in");

        await SortAsync(temp);

        Assert.Equal(before, temp.Snapshot("in"));
        Assert.Equal(before.Values, temp.Snapshot("out").Values);
    }

    [Fact]
    public async Task Different_files_with_the_same_name_are_both_kept()
    {
        using var temp = new TempFolder();
        temp.Write("in/1/a.jpg", SampleMedia.Jpeg(Taken, seed: 1));
        temp.Write("in/2/a.jpg", SampleMedia.Jpeg(Taken, seed: 2));

        await SortAsync(temp);

        Assert.Equal(["a (1).jpg", "a.jpg"], temp.Snapshot("out").Keys.Select(k => k.Split('/')[^1]).Order(StringComparer.Ordinal));
        Assert.Equal(2, temp.Snapshot("out").Values.Distinct().Count());
    }

    [Fact]
    public async Task Identical_files_are_sorted_once()
    {
        using var temp = new TempFolder();
        temp.Write("in/1/a.jpg", SampleMedia.Jpeg(Taken));
        temp.Write("in/2/b.jpg", SampleMedia.Jpeg(Taken));

        var plan = await PlanAsync(temp);

        Assert.Equal(1, plan.Count(PlanAction.Copy));
        Assert.Equal(1, plan.Count(PlanAction.SkipDuplicate));
    }

    [Fact]
    public async Task Sorting_again_adds_nothing()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        await SortAsync(temp);

        Assert.DoesNotContain((await PlanAsync(temp)).Items, i => i.IsActionable);
    }

    [Fact]
    public async Task Wrong_extension_is_corrected_in_the_gallery()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Jpeg(Taken));

        await SortAsync(temp);

        Assert.EndsWith("/a.jpg", Assert.Single(temp.Snapshot("out")).Key);
    }

    [Fact]
    public async Task Truncated_photo_goes_to_broken()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken)[..^2]);

        await SortAsync(temp);

        Assert.Equal("out/Broken/Photos/a.jpg", Assert.Single(temp.Snapshot("out")).Key);
    }

    [LinuxFact]
    public async Task Names_that_differ_only_in_case_are_separate_files()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken, seed: 1));
        temp.Write("in/A.jpg", SampleMedia.Jpeg(Taken, seed: 2));

        await SortAsync(temp);

        Assert.Equal(2, temp.Snapshot("out").Values.Distinct().Count());
    }

    [Theory]
    [InlineData("{Year}/{Kind}/{Month}", "2021/Photos/06 June")]
    [InlineData("{Kind}\\{Year}\\{MonthNum}-{Day}", "Photos/2021/06-15")]
    [InlineData("{Source}/{Format}", "Taken/JPEG")]
    [InlineData("a:b/{Year}", "a_b/2021")]
    public void Expands_layouts_the_same_way_everywhere(string template, string expected) =>
        Assert.Equal(expected, LayoutTemplate.Expand(template, Taken, MediaKind.Photo, DateSource.Metadata, "JPEG").Replace('\\', '/'));

    [Theory]
    [InlineData("")]
    [InlineData("{Nope}")]
    [InlineData("../{Year}")]
    [InlineData("/{Year}")]
    public void Rejects_unsafe_layouts(string template) => Assert.NotNull(LayoutTemplate.Validate(template));

    private static Task<SortPlan> PlanAsync(TempFolder temp) => new Planner().BuildAsync(Samples.Sort(temp), null, CancellationToken.None);

    private static async Task SortAsync(TempFolder temp)
    {
        var result = await Executor.ExecuteAsync(await PlanAsync(temp), null, CancellationToken.None);
        Assert.Empty(result.Skipped);
    }
}
