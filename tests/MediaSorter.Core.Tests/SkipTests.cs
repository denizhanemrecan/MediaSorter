using System.Text.Json;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;

namespace MediaSorter.Core.Tests;

public class SkipTests
{
    private static readonly FileType Heic = new(MediaKind.Photo, "HEIC", ".heic");

    [Fact]
    public async Task Media_files_of_unknown_formats_are_listed_with_their_reason_but_other_files_are_not()
    {
        using var temp = new TempFolder();
        temp.Write("in/new format.jxl", "not known here"u8.ToArray());
        temp.Write("in/notes.txt", "hello"u8.ToArray());

        var plan = await new Planner().BuildAsync(Samples.Sort(temp), null, CancellationToken.None);

        Assert.Equal([("new format.jxl", SkipReason.UnknownFormat)],
            plan.Skipped.Select(s => (Path.GetFileName(s.Path), s.Reason)));
    }

    [Fact]
    public async Task A_file_in_use_is_skipped_with_that_reason_and_not_called_damaged()
    {
        using var temp = new TempFolder();
        var path = temp.Write("in/busy.jpg", SampleMedia.Jpeg());
        SortPlan plan;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            plan = await new Planner().BuildAsync(Samples.Sort(temp), null, CancellationToken.None);

        var item = Assert.Single(plan.Items);
        Assert.Equal(PlanAction.SkipError, item.Action);
        Assert.Equal(SkipReason.InUse, Assert.Single(plan.Skipped).Reason);
        Assert.Contains("in use by another program", item.Note);
    }

    [Fact]
    public async Task A_missing_source_folder_and_a_file_that_vanished_are_reported()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg());
        var options = Samples.Sort(temp) with { Sources = [temp.At("in"), temp.At("gone")] };
        var plan = await new Planner().BuildAsync(options, null, CancellationToken.None);
        var folder = Assert.Single(plan.Skipped);
        Assert.True(folder.IsFolder);
        Assert.Equal("Couldn't check this folder: no longer there.", folder.Explain());

        File.Delete(temp.At("in", "a.jpg"));
        var result = await Executor.ExecuteAsync(plan, null, CancellationToken.None);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal("Couldn't copy this JPEG photo: no longer there.", skipped.Explain());
    }

    [UnixFact]
    public async Task Links_to_media_are_listed_and_not_followed()
    {
        using var temp = new TempFolder();
        temp.Write("elsewhere/a.jpg", SampleMedia.Jpeg());
        File.CreateSymbolicLink(Path.Combine(temp.Folder("in"), "link.jpg"), temp.At("elsewhere", "a.jpg"));

        var plan = await new Planner().BuildAsync(Samples.Sort(temp), null, CancellationToken.None);

        Assert.Empty(plan.Items);
        Assert.Equal(SkipReason.Link, Assert.Single(plan.Skipped).Reason);
    }

    [Fact]
    public void Missing_ffmpeg_is_told_but_is_nothing_to_report()
    {
        var files = new[] { new SkippedFile("a.heic", Heic, SkipStep.DeepCheck, SkipReason.NeedsFfmpeg) };
        Assert.Contains("ffmpeg", files[0].Explain());
        Assert.False(SkipReport.IsUseful(files));
    }

    [Fact]
    public async Task The_inbox_result_keeps_its_reasons_when_saved()
    {
        using var temp = new TempFolder();
        temp.Write("in/new format.jxl", "not known here"u8.ToArray());
        temp.Folder("out");
        var result = await InboxSorter.RunAsync(new InboxJob(temp.At("in"), temp.At("out")), TimeSpan.Zero, waitForSettle: false, 1, null, CancellationToken.None);

        var restored = JsonSerializer.Deserialize<InboxResult>(JsonSerializer.Serialize(result))!;
        Assert.Equal(SkipReason.UnknownFormat, Assert.Single(restored.Skipped!).Reason);
        Assert.Equal(result.Skipped![0].Explain(), restored.Skipped![0].Explain());
    }

    [Fact]
    public void Groups_count_files_and_formats()
    {
        var group = Assert.Single(SkipGroup.Of(
        [
            new SkippedFile("a.heic", Heic, SkipStep.CompareLooks, SkipReason.PictureUnreadable),
            new SkippedFile("b.heic", Heic, SkipStep.CompareLooks, SkipReason.PictureUnreadable),
            new SkippedFile("c.jpg", new FileType(MediaKind.Photo, "JPEG", ".jpg"), SkipStep.CompareLooks, SkipReason.PictureUnreadable)
        ]));
        Assert.Equal("Couldn't compare the look of 3 photos: the picture could not be read.", group.Explain());
        Assert.Equal("2 HEIC, 1 JPEG", group.Formats);
    }

    [Theory]
    [InlineData(@"C:\Users\Ayşe Yılmaz\Bodrum 2024\IMG_20240714_120000.heic: Access denied")]
    [InlineData("/home/ayse/Bodrum/IMG_1.heic: Invalid data")]
    [InlineData("Could not open 'C:\\Users\\Ayşe Yılmaz\\a.heic'")]
    [InlineData("Error opening input Bodrum 2024")]
    [InlineData("error in IMG_20240714_120000")]
    [InlineData("taken 2024-07-14 12:00:00 at 37.034407, 27.430540")]
    [InlineData("contact ayse@example.com")]
    [InlineData("unknown tag \"Ayşe Yılmaz\"")]
    [InlineData("other.heic is broken")]
    public void Reports_hold_no_names_folders_dates_or_places(string detail)
    {
        var path = @"C:\Users\Ayşe Yılmaz\Bodrum 2024\IMG_20240714_120000.heic";
        var report = SkipReport.Create([new SkippedFile(path, Heic, SkipStep.Recover, SkipReason.NothingUsable, detail)]);

        var sent = report.Title + report.Body + Uri.UnescapeDataString(report.IssuePage.AbsoluteUri);
        foreach (var secret in new[] { "Ayşe", "ayse", "Yılmaz", "Bodrum", "IMG_", "Users", "home", "2024", "37.0344", "27.4305", "example.com", "other.heic" })
            Assert.DoesNotContain(secret, sent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HEIC", report.Title);
        Assert.Contains("NothingUsable", report.Body);
    }

    [Theory]
    [InlineData("[hevc @ 000001f2a3b4c5d6] Invalid NAL unit size", "[hevc] Invalid NAL unit size")]
    [InlineData("IOException 0x80070017", "IOException 0x80070017")]
    public void Reports_keep_technical_details(string detail, string expected) =>
        Assert.Contains($"| {expected} |", SkipReport.Create([new SkippedFile("x.heic", Heic, SkipStep.Recover, SkipReason.NothingUsable, detail)]).Body);

    [Fact]
    public void A_system_error_never_carries_its_message()
    {
        var skipped = SkippedFile.From(@"D:\Private\a.heic", SkipStep.Copy, new IOException(@"The device is not ready : 'D:\Private\a.heic'"), Heic);
        Assert.DoesNotContain("Private", skipped.Detail);
        Assert.DoesNotContain("Private", SkipReport.Create([skipped]).Body);
    }

    [Fact]
    public void An_unfamiliar_extension_is_not_part_of_a_report()
    {
        var report = SkipReport.Create([new SkippedFile("a.Yılmaz", FileType.Unknown, SkipStep.Copy, SkipReason.CannotRead)]);
        Assert.DoesNotContain("lmaz", report.Title + report.Body);
    }

    [Fact]
    public void A_long_report_still_fits_in_a_link()
    {
        var files = Enumerable.Range(0, 500).Select(i => new SkippedFile("x.heic", Heic, SkipStep.Recover, SkipReason.NothingUsable, $"error number {i}"));
        var report = SkipReport.Create(files);
        Assert.True(report.IssuePage.AbsoluteUri.Length <= 6000);
        Assert.Contains("did not fit", Uri.UnescapeDataString(report.IssuePage.AbsoluteUri));
        Assert.Contains("error number 499", report.Body);
    }
}
