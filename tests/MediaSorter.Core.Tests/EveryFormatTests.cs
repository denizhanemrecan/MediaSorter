using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Recovery;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class EveryFormatTests
{
    private static readonly DateTime CameraClock = new(2019, 7, 5, 13, 20, 30);
    private static readonly VerifyOptions Full = new(FfmpegTools.Locate(), DecodePhotos: true, ProbeVideos: true);

    private static readonly Dictionary<string, string> SampleOf = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Samples"))
        .ToDictionary(f => FileTypeDetector.Detect(f).Format);

    public static TheoryData<string> Formats => new(FileTypeDetector.KnownFormats.Keys);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Is_recognised_named_and_set_apart(string format)
    {
        using var temp = new TempFolder();
        var sample = Sample(format);
        var type = FileTypeDetector.Detect(sample);
        var content = File.ReadAllBytes(sample);
        temp.Write("in/20190705_132030" + type.Extension, content);
        temp.Write("in/misnamed/20200101_101010.xyz", [.. content, 0]);
        temp.Write("in/other/Screenshot_20210615-101010" + type.Extension, [.. content, 0, 0]);

        var plan = await new Planner().BuildAsync(Samples.Sort(temp) with
        {
            Naming = new FileNaming(WithTime: false),
            DetectClutter = true,
            SetAside = new HashSet<ClutterKind> { ClutterKind.Screenshot }
        }, null, CancellationToken.None);

        Assert.True(FileTypeDetector.HasMediaExtension(sample), "extension is not known");
        Assert.Equal(2, plan.Count(PlanCategory.Gallery));
        Assert.Equal(1, plan.Count(PlanCategory.SetAside));
        Assert.All(plan.Items, i => Assert.Equal(type.Extension, Path.GetExtension(i.Destination)));
        Assert.All(plan.Items.Where(i => i.Category == PlanCategory.Gallery), i => Assert.Matches(@"^\d\d \w{3} 20(19|20)", Path.GetFileName(i.Destination!)));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Gives_its_capture_date(string format)
    {
        using var temp = new TempFolder();
        var path = format is "MPEG-TS" or "M2TS" ? temp.Write("clip", SampleFormats.Avchd(hasTimecodes: format == "M2TS")) : Sample(format);

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Expect(format, FormatFeature.CaptureDate, date.Source == DateSource.Metadata && (date.Value == CameraClock || date.Value == SampleFormats.TakenAt));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Gives_its_location(string format)
    {
        var place = MediaLocation.Read(Sample(format), FileTypeDetector.Detect(Sample(format)));
        Expect(format, FormatFeature.Location, place is not null && Math.Abs(place.Latitude - 41.0082) < 0.001 && Math.Abs(place.Longitude - 28.9784) < 0.001);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Goes_into_its_city_folder_or_says_why_not(string format)
    {
        using var temp = new TempFolder();
        temp.Write("in/20190705_132030" + Path.GetExtension(Sample(format)), File.ReadAllBytes(Sample(format)));

        var plan = await new Planner().BuildAsync(Samples.Sort(temp) with { Template = LayoutTemplate.WithCity(LayoutTemplate.KindFirst) }, null, CancellationToken.None);

        var item = Assert.Single(plan.Items);
        bool isInCity = Path.GetFileName(Path.GetDirectoryName(item.Destination)) == "Istanbul";
        Expect(format, FormatFeature.Location, isInCity, item.Note);
        Assert.Equal(!isInCity, item.Note.Contains($"{format} files can't hold a location"));
    }

    [FfmpegTheory]
    [MemberData(nameof(Formats))]
    public async Task Is_healthy_when_whole_and_not_when_cut_or_blanked(string format)
    {
        using var temp = new TempFolder();
        var content = File.ReadAllBytes(Sample(format));
        var extension = Path.GetExtension(Sample(format));
        var cut = temp.Write("cut" + extension, content[..(content.Length * 6 / 10)]);
        content.AsSpan(content.Length / 2, content.Length / 4).Clear();
        var blanked = temp.Write("blanked" + extension, content);

        var whole = await CheckAsync(Sample(format));
        Assert.False(whole.IsBroken, whole.Reason);
        Expect(format, FormatFeature.MissingEnd, (await CheckAsync(cut)).IsBroken);
        Expect(format, FormatFeature.Damage, (await CheckAsync(blanked)).IsBroken);
    }

    [FfmpegTheory]
    [MemberData(nameof(Formats))]
    public async Task Shows_a_preview(string format)
    {
        if (!await FfmpegSupport.ReadsAsync(format))
            return;
        Expect(format, FormatFeature.Preview, await Full.Ffmpeg!.RenderPreviewAsync(Sample(format), format, 200, CancellationToken.None) is { Length: > 1000 });
    }

    [FfmpegTheory]
    [MemberData(nameof(Formats))]
    public async Task Gives_something_back_when_cut(string format)
    {
        using var temp = new TempFolder();
        var content = File.ReadAllBytes(Sample(format));
        var cut = temp.Write("cut" + Path.GetExtension(Sample(format)), content[..(content.Length * 6 / 10)]);

        if (!await FfmpegSupport.RepairsAsync(format))
            return;
        var (recovered, message) = FileTypeDetector.KnownFormats[format] == MediaKind.Photo ? await RecoverPhotoAsync() : await RecoverVideoAsync();
        Expect(format, FormatFeature.Recovery, recovered, message);

        async Task<(bool, string)> RecoverPhotoAsync()
        {
            var result = await new PhotoRecovery(Full.Ffmpeg!).RecoverAsync(cut, temp.At("out"), CancellationToken.None);
            return (result.Success, result.Message);
        }

        async Task<(bool, string)> RecoverVideoAsync()
        {
            var result = await new VideoRecovery(Full.Ffmpeg!).RecoverAsync(cut, temp.At("out", "cut.mp4"), new RecoveryOptions(), null, CancellationToken.None);
            return (result.Success, result.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Tells_why_it_was_skipped_when_in_use(string format)
    {
        using var temp = new TempFolder();
        var sample = Sample(format);
        var path = temp.Write("in/busy" + Path.GetExtension(sample), File.ReadAllBytes(sample));
        SortPlan plan;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            plan = await new Planner().BuildAsync(Samples.Sort(temp), null, CancellationToken.None);

        var skipped = Assert.Single(plan.Skipped);
        Assert.Equal(SkipReason.InUse, skipped.Reason);
        Assert.True(SkipReport.IsUseful([skipped with { Type = FileTypeDetector.Detect(path), Reason = SkipReason.PictureUnreadable }]));
        Assert.Contains(format, SkipReport.Create([skipped with { Type = FileTypeDetector.Detect(path) }]).Body);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Tells_why_its_copies_were_not_compared_when_in_use(string format)
    {
        using var temp = new TempFolder();
        var sample = Sample(format);
        var busy = temp.Write("in/busy" + Path.GetExtension(sample), File.ReadAllBytes(sample));
        temp.Write("in/copy" + Path.GetExtension(sample), File.ReadAllBytes(sample));
        DuplicateReport report;
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            report = await DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [temp.At("in")], TargetRoot = temp.At("in"), FindSimilar = false }, null, CancellationToken.None);

        Assert.Equal((busy, SkipReason.InUse), (Assert.Single(report.Skipped).Path, report.Skipped[0].Reason));
        Assert.Empty(report.Exact);
    }

    private static void Expect(string format, FormatFeature feature, bool works, string details = "")
    {
        if (works)
            return;
        Assert.True(FormatLimits.Lacks(format, feature), $"{feature} does not work for {format}, and the app does not say so. {details}");
        Assert.NotEmpty(new FileType(MediaKind.Unknown, format, "").Describe());
    }

    private static string Sample(string format) =>
        SampleOf.TryGetValue(format, out var path) ? path : throw new InvalidOperationException($"Add a sample file for {format} to the Samples folder.");

    private static Task<HealthReport> CheckAsync(string path) => HealthChecker.CheckAsync(path, FileTypeDetector.Detect(path), Full, CancellationToken.None);
}
