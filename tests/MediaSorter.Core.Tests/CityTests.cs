using System.IO.Compression;
using System.Text;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Places;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class CityTests
{
    [Theory]
    [InlineData(41.0082, 28.9784, "Istanbul")]
    [InlineData(40.9903, 29.0275, "Istanbul")]
    [InlineData(41.0430, 29.0094, "Istanbul")]
    [InlineData(41.0200, 28.5850, "Istanbul")]
    [InlineData(39.9179, 32.8627, "Ankara")]
    [InlineData(38.4590, 27.1150, "İzmir")]
    [InlineData(36.2000, 29.6400, "Kaş")]
    [InlineData(40.6782, -73.9442, "New York City")]
    [InlineData(48.8584, 2.2945, "Paris")]
    [InlineData(37.8044, -122.2712, "Oakland")]
    public void Finds_the_city_of_a_place_or_district(double latitude, double longitude, string city) =>
        Assert.Equal(city, CityFinder.Bundled.Find(new MediaLocation(latitude, longitude)));

    [Theory]
    [InlineData(30, -40)]
    [InlineData(89.99, 10)]
    [InlineData(double.NaN, 29)]
    [InlineData(41, double.PositiveInfinity)]
    public void Finds_nothing_far_from_any_city(double latitude, double longitude) =>
        Assert.Null(CityFinder.Bundled.Find(new MediaLocation(latitude, longitude)));

    [Theory]
    [InlineData(10, 179.95, "East")]
    [InlineData(10, -179.95, "East")]
    [InlineData(-0.05, 0.05, "Middle")]
    [InlineData(70.1, 21.0, "North")]
    [InlineData(70.6, 20, null)]
    public void Finds_the_nearest_across_every_edge(double latitude, double longitude, string? city)
    {
        using var list = new MemoryStream();
        using (var zip = new GZipStream(list, CompressionMode.Compress, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes("East\nMiddle\nNorth\n\n10.000 179.990 0\n0.010 -0.010 1\n70.100 20.000 2\n"));
        list.Position = 0;

        Assert.Equal(city, CityFinder.Read(list).Find(new MediaLocation(latitude, longitude)));
    }

    [Theory]
    [InlineData("{Kind}/{Year}/{Month}", "{Kind}/{Year}/{Month}/{City}")]
    [InlineData("{Year}/{Month}/{Kind}", "{Year}/{Month}/{City}/{Kind}")]
    [InlineData("{Year}\\{MonthNum}-{Day}", "{Year}/{MonthNum}-{Day}/{City}")]
    [InlineData("{Year}/{Kind}", "{Year}/{Kind}/{City}")]
    [InlineData("{City}/{Year}", "{City}/{Year}")]
    [InlineData("", "")]
    public void Puts_the_city_under_the_month(string layout, string expected) => Assert.Equal(expected, LayoutTemplate.WithCity(layout));

    [Fact]
    public async Task Files_without_a_location_stay_in_the_month_folder_and_say_why()
    {
        using var temp = new TempFolder();
        temp.Write("in/20200908_100000.mp4", SampleFormats.LocatedMovie());
        temp.Write("in/20200908_110000.jpg", SampleMedia.Jpeg());
        temp.Write("in/20200908_120000.gif", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.gif")));
        var options = Samples.Sort(temp) with { Template = LayoutTemplate.WithCity(LayoutTemplate.KindFirst) };

        var plan = await new Planner().BuildAsync(options, null, CancellationToken.None);

        Assert.Equal(temp.At("out", "Gallery", "Videos", "2020", "09 September", "Istanbul", "20200908_100000.mp4"), Find(".mp4").Destination);
        Assert.Equal(temp.At("out", "Gallery", "Photos", "2020", "09 September", "20200908_110000.jpg"), Find(".jpg").Destination);
        Assert.Equal(temp.At("out", "Gallery", "Photos", "2020", "09 September", "20200908_120000.gif"), Find(".gif").Destination);
        Assert.Empty(Find(".mp4").Note);
        Assert.Contains("no location in the file", Find(".jpg").Note);
        Assert.Contains("GIF files can't hold a location", Find(".gif").Note);

        PlanItem Find(string extension) => plan.Items.Single(i => i.SourcePath.EndsWith(extension, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Can_be_turned_on_and_off_without_a_new_check()
    {
        using var temp = new TempFolder();
        temp.Write("in/20200908_100000.mp4", SampleFormats.LocatedMovie());
        var planner = new Planner();
        var plain = Samples.Sort(temp);
        var byCity = plain with { Template = LayoutTemplate.WithCity(plain.Template) };

        var first = await planner.BuildAsync(plain, null, CancellationToken.None);
        var second = planner.Replan(first, byCity, CancellationToken.None);
        var third = planner.Replan(second, plain, CancellationToken.None);

        Assert.DoesNotContain("Istanbul", first.Items[0].Destination);
        Assert.Contains("Istanbul", second.Items[0].Destination);
        Assert.Equal(first.Items[0].Destination, third.Items[0].Destination);
    }

    [Fact]
    public async Task Inbox_uses_city_folders_only_when_asked()
    {
        using var temp = new TempFolder();
        temp.Write("inbox/20190705_132030.mp4", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.mp4")));
        var job = new InboxJob(temp.At("inbox"), temp.Folder("target")) { CityFolders = true };

        await InboxSorter.RunAsync(job, TimeSpan.Zero, waitForSettle: false, 2, null, CancellationToken.None);

        Assert.Equal("target/Gallery/Videos/2019/07 July/Istanbul/20190705_132030.mp4", Assert.Single(temp.Snapshot("target")).Key);
        Assert.Equal(LayoutTemplate.KindFirst, new InboxJob("", "").Template);
    }
}
