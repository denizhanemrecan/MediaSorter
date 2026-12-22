using MediaSorter.Core.Analysis;
using MediaSorter.Core.Import;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class DateNameTests
{
    private static readonly DateTime Taken = new(2016, 1, 14, 11, 52, 0);
    private static readonly FileNaming WithTime = new();
    private static readonly FileNaming WithoutTime = new(WithTime: false);

    [Theory]
    [InlineData(DateNameStyle.DayFirst, true, "", "14 Jan 2016 11.52")]
    [InlineData(DateNameStyle.DayFirst, false, "", "14 Jan 2016")]
    [InlineData(DateNameStyle.DayFirst, true, "İş", "İş 14 Jan 2016 11.52")]
    [InlineData(DateNameStyle.LongMonth, true, "", "14 January 2016 11.52")]
    [InlineData(DateNameStyle.YearFirst, true, "Trip", "Trip 2016-01-14 11.52")]
    [InlineData(DateNameStyle.DayFirst, false, " a/b:c*? ", "a_b_c__ 14 Jan 2016")]
    [InlineData(DateNameStyle.DayFirst, false, "../..", "_ 14 Jan 2016")]
    [InlineData(DateNameStyle.DayFirst, false, " .. ", "14 Jan 2016")]
    public void Builds_names_that_are_valid_everywhere(DateNameStyle style, bool withTime, string text, string expected) =>
        Assert.Equal(expected, new FileNaming(style, withTime, text).NameFor(Taken, hasTime: true));

    [Fact]
    public void Long_text_is_cut_without_breaking_a_character()
    {
        var name = new FileNaming(WithTime: false, Text: new string('a', FileNaming.MaxTextLength - 1) + "😀😀").NameFor(Taken, hasTime: true);

        Assert.Equal(new string('a', FileNaming.MaxTextLength - 1) + " 14 Jan 2016", name);
    }

    [Theory]
    [InlineData(DateNameStyle.DayFirst)]
    [InlineData(DateNameStyle.LongMonth)]
    [InlineData(DateNameStyle.YearFirst)]
    public void Date_can_be_read_back_from_a_numbered_name(DateNameStyle style)
    {
        Assert.True(DateResolver.TryFromFileName(new FileNaming(style, Text: "İş").NameFor(Taken, hasTime: true) + " (2)", out var date));
        Assert.Equal(Taken, date);
    }

    [Fact]
    public async Task Photos_of_the_same_minute_are_numbered_in_the_order_taken()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken.AddSeconds(40), seed: 3));
        temp.Write("in/b.jpg", SampleMedia.Jpeg(Taken.AddSeconds(5), seed: 1));
        temp.Write("in/c.jpg", SampleMedia.Jpeg(Taken.AddSeconds(20), seed: 2));

        var names = NamesBySource(await PlanAsync(temp, WithTime));

        Assert.Equal("14 Jan 2016 11.52.jpg", names["b.jpg"]);
        Assert.Equal("14 Jan 2016 11.52 (2).jpg", names["c.jpg"]);
        Assert.Equal("14 Jan 2016 11.52 (3).jpg", names["a.jpg"]);
    }

    [Fact]
    public async Task Later_runs_continue_the_numbers_and_never_overwrite()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken, seed: 1));
        await SortAsync(temp, WithoutTime);
        temp.Write("in/b.jpg", SampleMedia.Jpeg(Taken.AddHours(1), seed: 2));
        temp.Write("in/c.jpg", SampleMedia.Jpeg(Taken.AddHours(2), seed: 3));
        await SortAsync(temp, WithoutTime);

        Assert.Equal(["14 Jan 2016 (2).jpg", "14 Jan 2016 (3).jpg", "14 Jan 2016.jpg"], OutputNames(temp));
        Assert.Equal(3, temp.Snapshot("out").Values.Distinct().Count());
        Assert.DoesNotContain((await PlanAsync(temp, WithoutTime)).Items, i => i.IsActionable);
    }

    [Fact]
    public async Task Files_of_one_shot_keep_sharing_a_name()
    {
        using var temp = new TempFolder();
        temp.Write("in/IMG_1.jpg", SampleMedia.Jpeg(Taken.AddSeconds(1)));
        temp.Write("in/IMG_2.jpg", SampleMedia.Jpeg(Taken.AddSeconds(30), seed: 2));
        temp.Write("in/IMG_2.mp4", SampleMedia.Mp4(Taken.AddSeconds(32).ToUniversalTime()));

        var names = NamesBySource(await PlanAsync(temp, WithTime, "{Year}"));

        Assert.Equal("14 Jan 2016 11.52 (2).jpg", names["IMG_2.jpg"]);
        Assert.Equal("14 Jan 2016 11.52 (2).mp4", names["IMG_2.mp4"]);
    }

    [Fact]
    public async Task Unrelated_files_with_the_same_old_name_get_their_own_dates()
    {
        using var temp = new TempFolder();
        temp.Write("in/1.jpg", SampleMedia.Jpeg(Taken));
        temp.Write("in/1.mp4", SampleMedia.Mp4(Taken.AddDays(1).ToUniversalTime()));

        var names = NamesBySource(await PlanAsync(temp, WithTime, "{Year}"));

        Assert.Equal("15 Jan 2016 11.52.mp4", names["1.mp4"]);
    }

    [Fact]
    public async Task Only_a_real_capture_date_changes_the_name()
    {
        using var temp = new TempFolder();
        temp.Write("in/IMG_7.png", SampleMedia.Png(), Taken);
        temp.Write("in/IMG-20160114-WA0001.png", SampleMedia.Png(seed: 2));
        temp.Write("in/broken.jpg", SampleMedia.Jpeg(Taken)[..^2]);

        var names = NamesBySource(await PlanAsync(temp, WithTime));

        Assert.Equal("IMG_7.png", names["IMG_7.png"]);
        Assert.Equal("14 Jan 2016.png", names["IMG-20160114-WA0001.png"]);
        Assert.Equal("broken.jpg", names["broken.jpg"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_brings_the_old_names_back(bool move)
    {
        using var temp = new TempFolder();
        temp.Write("in/IMG_1.jpg", SampleMedia.Jpeg(Taken, seed: 1));
        temp.Write("in/IMG_2.jpg", SampleMedia.Jpeg(Taken, seed: 2));
        var before = temp.Snapshot("in");

        var result = await SortAsync(temp, WithTime, move);
        await Executor.UndoAsync(result.JournalPath, null, CancellationToken.None);

        Assert.Equal(before, temp.Snapshot("in"));
        Assert.Empty(temp.Snapshot("out"));
    }

    [Fact]
    public async Task Import_and_inbox_recognise_renamed_files()
    {
        using var temp = new TempFolder();
        temp.Write("card/IMG_20160114_115200.png", SampleMedia.Png());
        var options = Importer.CopyOnly(new SortOptions { Sources = [temp.At("card")], TargetRoot = temp.At("out"), Naming = WithTime });
        await Importer.RunAsync((await ScanAsync(options)).Plan, null, CancellationToken.None);
        Assert.Equal(["14 Jan 2016 11.52.png"], OutputNames(temp));

        var again = await ScanAsync(options);
        temp.Write("inbox/IMG_20160114_115200.png", SampleMedia.Png());
        var inbox = await InboxSorter.RunAsync(new InboxJob(temp.At("inbox"), temp.At("out")), TimeSpan.Zero, waitForSettle: false, 2, null, CancellationToken.None);

        Assert.Equal((1, 0), (again.InGallery, again.Plan.Items.Count));
        Assert.Equal((0, 1), (inbox.Sorted, inbox.Duplicates));
    }

    private static Task<ImportScan> ScanAsync(SortOptions options) =>
        Importer.ScanAsync(new Planner(), options, includeRemoved: false, null, CancellationToken.None);

    private static Task<SortPlan> PlanAsync(TempFolder temp, FileNaming naming, string template = LayoutTemplate.Default, bool move = false) =>
        new Planner().BuildAsync(Samples.Sort(temp, move) with { Naming = naming, Template = template }, null, CancellationToken.None);

    private static async Task<ExecutionResult> SortAsync(TempFolder temp, FileNaming naming, bool move = false)
    {
        var result = await Executor.ExecuteAsync(await PlanAsync(temp, naming, move: move), null, CancellationToken.None);
        Assert.Empty(result.Skipped);
        return result;
    }

    private static Dictionary<string, string> NamesBySource(SortPlan plan) =>
        plan.Items.ToDictionary(i => Path.GetFileName(i.SourcePath), i => Path.GetFileName(i.Destination!));

    private static IEnumerable<string> OutputNames(TempFolder temp) =>
        temp.Snapshot("out").Keys.Select(k => k.Split('/')[^1]).Order(StringComparer.Ordinal);
}
