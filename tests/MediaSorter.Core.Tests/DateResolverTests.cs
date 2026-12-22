using System.Text;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Tests;

public class DateResolverTests
{
    private static readonly DateTime Taken = new(2019, 3, 4, 5, 6, 7);

    [Fact]
    public void Capture_date_wins_over_file_name_and_file_dates()
    {
        using var temp = new TempFolder();
        var path = temp.Write("IMG_20230714_120000.jpg", SampleMedia.Jpeg(Taken), new DateTime(2024, 1, 1));

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Assert.Equal(DateSource.Metadata, date.Source);
        Assert.Equal(Taken, date.Value);
    }

    [Fact]
    public void File_name_wins_over_file_dates()
    {
        using var temp = new TempFolder();
        var path = temp.Write("IMG_20230714_120001.jpg", SampleMedia.Jpeg(), new DateTime(2024, 1, 1));

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Assert.Equal(DateSource.FileName, date.Source);
        Assert.Equal(new DateTime(2023, 7, 14, 12, 0, 1), date.Value);
    }

    [Fact]
    public void File_dates_are_the_last_resort()
    {
        using var temp = new TempFolder();
        var modified = new DateTime(2018, 5, 6, 7, 8, 9);
        var path = temp.Write("holiday.jpg", SampleMedia.Jpeg(), modified);

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Assert.Equal(DateSource.FileSystem, date.Source);
        Assert.Equal(modified, date.Value);
    }

    [Fact]
    public void Implausible_capture_date_is_ignored()
    {
        using var temp = new TempFolder();
        var path = temp.Write("2021-02-03.jpg", SampleMedia.Jpeg(new DateTime(1970, 1, 1)));

        Assert.Equal(new DateTime(2021, 2, 3), DateResolver.Resolve(path, FileTypeDetector.Detect(path)).Value);
    }

    [Fact]
    public void Video_time_is_converted_from_utc()
    {
        using var temp = new TempFolder();
        var utc = new DateTime(2020, 8, 9, 10, 11, 12, DateTimeKind.Utc);
        var path = temp.Write("clip.mp4", SampleMedia.Mp4(utc));

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Assert.Equal(DateSource.Metadata, date.Source);
        Assert.Equal(utc.ToLocalTime(), date.Value);
    }

    [Theory]
    [InlineData("IMG_20230714_153012", "2023-07-14T15:30:12")]
    [InlineData("IMG-20230714-WA0001", "2023-07-14T00:00:00")]
    [InlineData("Screenshot 2022-01-31 at 09.05.01", "2022-01-31T00:00:00")]
    [InlineData("PXL_20211225_080910123", "2021-12-25T00:00:00")]
    [InlineData("14 Temmuz 2020", "2020-07-14T00:00:00")]
    [InlineData("3 Ağustos 2019 14.25", "2019-08-03T14:25:00")]
    [InlineData("5 March 2018", "2018-03-05T00:00:00")]
    public void Reads_dates_from_file_names(string name, string expected)
    {
        Assert.True(DateResolver.TryFromFileName(name, out var date));
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Fact]
    public void Reads_month_names_that_macos_stores_decomposed()
    {
        Assert.True(DateResolver.TryFromFileName("3 Ağustos 2019".Normalize(NormalizationForm.FormD), out var date));
        Assert.Equal(new DateTime(2019, 8, 3), date);
    }

    [Theory]
    [InlineData("DSC_0042")]
    [InlineData("20231301_000000")]
    [InlineData("31-02-2020")]
    [InlineData("1234567890123456")]
    [InlineData("29990101")]
    public void Does_not_invent_dates(string name) => Assert.False(DateResolver.TryFromFileName(name, out _));

    [Fact]
    public void Creation_date_of_a_later_copy_is_ignored()
    {
        var modified = new DateTime(2015, 1, 1);

        Assert.Equal(modified, DateResolver.FromFileSystem(new DateTime(2024, 1, 1), modified).Value);
        Assert.Equal(new DateTime(2014, 1, 1), DateResolver.FromFileSystem(new DateTime(2014, 1, 1), modified).Value);
    }
}
