using MediaSorter.Core.Analysis;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Import;
using MediaSorter.Core.Recovery;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class AllFormatsTests
{
    private static readonly DateTime CameraClock = new(2019, 7, 5, 13, 20, 30);

    public static TheoryData<string> Videos => new("mkv", "avi", "flv", "wmv", "ts", "m2ts");

    [Theory]
    [MemberData(nameof(Videos))]
    public void Reads_the_recording_date_of_every_container(string extension)
    {
        using var temp = new TempFolder();
        var path = temp.Write("clip." + extension, ContentOf(extension));

        var date = DateResolver.Resolve(path, FileTypeDetector.Detect(path));

        Assert.Equal(DateSource.Metadata, date.Source);
        Assert.Equal(extension is "avi" or "ts" or "m2ts" ? CameraClock : SampleFormats.TakenAt, date.Value);
    }

    [Theory]
    [InlineData("2019-07-05T13:20:30+03:00")]
    [InlineData("2019-07-05 13:20:30")]
    [InlineData("2019:07:05 13:20:30")]
    public void Reads_dates_as_the_camera_clock_showed_them(string text) => Assert.Equal(CameraClock, ContainerDate.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("2019")]
    [InlineData("unknown")]
    public void Ignores_text_that_is_not_a_full_date(string text) => Assert.Null(ContainerDate.Parse(text));

    [Fact]
    public void Reads_locations_from_videos()
    {
        using var temp = new TempFolder();
        foreach (var path in new[] { temp.Write("a.mp4", SampleFormats.LocatedMovie()), temp.Write("a.mkv", SampleFormats.Matroska()) })
        {
            var place = MediaLocation.Read(path, FileTypeDetector.Detect(path));
            Assert.NotNull(place);
            Assert.Equal(41.0082, place.Latitude, 4);
            Assert.Equal(28.9784, place.Longitude, 4);
        }
        var without = temp.Write("b.mp4", SampleMedia.Mp4(SampleFormats.TakenUtc));
        Assert.Null(MediaLocation.Read(without, FileTypeDetector.Detect(without)));
    }

    [Theory]
    [InlineData("IIRO", "", false, "shot.orf", ".orf")]
    [InlineData("IIU\0", "", false, "shot.rw2", ".rw2")]
    [InlineData("II*\0", "NIKON CORPORATION", false, "shot.jpg", ".nef")]
    [InlineData("II*\0", "SONY", false, "shot.dat", ".arw")]
    [InlineData("II*\0", "Apple", true, "shot.tif", ".dng")]
    [InlineData("II*\0", "EPSON", false, "scan.dat", ".tif")]
    public void Recognises_raw_photos_by_content(string magic, string make, bool isDng, string name, string expected)
    {
        using var temp = new TempFolder();
        Assert.Equal(expected, FileTypeDetector.Detect(temp.Write(name, SampleFormats.Tiff(magic, make, isDng, hasSensorData: expected != ".tif"))).Extension);
    }

    [Theory]
    [InlineData("a.heic", "HEIC")]
    [InlineData("a.heif", "HEIC")]
    [InlineData("a.hif", "HEIC")]
    [InlineData("a.tif", "TIFF")]
    [InlineData("a.tiff", "TIFF")]
    [InlineData("a.nef", "RAW")]
    [InlineData("a.raw", "RAW")]
    [InlineData("a.dng", "RAW")]
    [InlineData("a.jxl", "JXL")]
    public async Task Photo_formats_keep_their_extension_give_their_date_and_show_a_missing_end(string name, string format)
    {
        using var temp = new TempFolder();
        var content = format switch { "HEIC" => SampleFormats.Heic(), "JXL" => SampleFormats.JpegXl(), _ => SampleFormats.Tiff(make: "NIKON") };
        var path = temp.Write(name, content);
        var type = FileTypeDetector.Detect(path);

        Assert.Equal(format, type.Format);
        Assert.True(FileTypeDetector.ExtensionMatches(path, type));
        Assert.True(FileTypeDetector.HasMediaExtension(path));
        Assert.Equal((CameraClock, DateSource.Metadata), DateResolver.Resolve(path, type) is var date ? (date.Value, date.Source) : default);
        Assert.False((await CheckStructureAsync(path)).IsBroken);
        Assert.True((await CheckStructureAsync(temp.Write("cut/" + name, content[..^40]))).IsBroken);
    }

    [Fact]
    public void Avif_with_a_general_brand_is_not_called_heic()
    {
        Assert.Equal("AVIF", FileTypeDetector.Detect(SampleFormats.Ftyp("mif1", "avif", "miaf")).Format);
        Assert.Equal("HEIC", FileTypeDetector.Detect(SampleFormats.Ftyp("mif1", "heic", "miaf")).Format);
    }

    [Fact]
    public async Task Notices_a_missing_end_without_ffmpeg()
    {
        using var temp = new TempFolder();
        byte[] padding = new byte[9000];
        foreach (var (name, content) in new[]
                 {
                     ("a.nef", SampleFormats.Tiff(make: "NIKON", pictureBytes: 9000)),
                     ("a.tif", SampleFormats.Tiff(pictureBytes: 9000)),
                     ("a.avi", SampleFormats.Avi(padding)),
                     ("a.mkv", SampleFormats.Matroska(padding))
                 })
        {
            Assert.False((await CheckStructureAsync(temp.Write("whole/" + name, content))).IsBroken, name);
            Assert.True((await CheckStructureAsync(temp.Write("cut/" + name, content[..^5000]))).IsBroken, name);
        }
    }

    [Fact]
    public async Task Sets_screen_recordings_apart()
    {
        using var temp = new TempFolder();
        var marked = temp.Write("clip.mp4", SampleFormats.MovieWith([.. "ReplayKitRecording"u8]));
        var named = temp.Write("Screencast 2024.webm", SampleFormats.Matroska());
        var plain = temp.Write("holiday.mp4", SampleFormats.LocatedMovie());

        Assert.Equal(ClutterKind.Screenshot, await ClutterAsync(marked));
        Assert.Equal(ClutterKind.Screenshot, await ClutterAsync(named));
        Assert.Equal(ClutterKind.None, await ClutterAsync(plain));
    }

    [FfmpegFact]
    public async Task Only_a_video_that_is_blurry_throughout_is_called_blurry()
    {
        using var temp = new TempFolder();
        var sharp = await SampleFormats.EncodeAsync(temp, "sharp.mp4", "mpeg4");
        var blurry = await SampleFormats.EncodeAsync(temp, "blurry.mp4", "mpeg4", filter: "gblur=sigma=12");
        var partly = await SampleFormats.EncodeAsync(temp, "partly.mp4", "mpeg4", filter: "gblur=sigma=12:enable='lt(t,1.5)'");

        Assert.Equal(ClutterKind.None, await ClutterAsync(sharp, FfmpegTools.Locate()));
        Assert.Equal(ClutterKind.Blurry, await ClutterAsync(blurry, FfmpegTools.Locate()));
        Assert.Equal(ClutterKind.None, await ClutterAsync(partly, FfmpegTools.Locate()));
    }

    [FfmpegFact]
    public async Task Shows_a_preview_and_saves_the_readable_part_of_every_video()
    {
        using var temp = new TempFolder();
        var ffmpeg = FfmpegTools.Locate()!;
        foreach (var (extension, codec) in new[] { ("mkv", "mpeg4"), ("avi", "mpeg4"), ("wmv", "wmv2"), ("flv", "flv1"), ("mpg", "mpeg2video"), ("ts", "mpeg2video") })
        {
            var path = await SampleFormats.EncodeAsync(temp, "whole." + extension, codec);
            Assert.NotNull(await ffmpeg.RenderPreviewAsync(path, FileTypeDetector.Detect(path).Format, 200, CancellationToken.None));

            var content = File.ReadAllBytes(path);
            var cut = temp.Write("cut." + extension, content[..(content.Length * 6 / 10)], modified: CameraClock);
            var result = await new VideoRecovery(ffmpeg).RecoverAsync(cut, temp.At("out", extension + ".mp4"), new RecoveryOptions(), null, CancellationToken.None);

            Assert.True(result.Success, $"{extension}: {result.Message}");
            Assert.True(result.Frames > 10, extension);
            Assert.EndsWith(".mkv", result.OutputPath);
            Assert.Equal(CameraClock, File.GetLastWriteTime(result.OutputPath!));
        }
    }

    [FfmpegFact]
    public async Task Saves_the_top_of_a_cut_png()
    {
        using var temp = new TempFolder();
        var png = SampleMedia.Png(width: 400, height: 400);
        var cut = temp.Write("cut.png", png[..(png.Length * 7 / 10)]);

        var result = await new PhotoRecovery(FfmpegTools.Locate()!).RecoverAsync(cut, temp.At("out"), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.EndsWith("_partial.png", Assert.Single(result.Outputs));
        Assert.False((await HealthChecker.CheckAsync(result.Outputs[0], FileTypeDetector.Detect(result.Outputs[0]), new VerifyOptions(FfmpegTools.Locate(), true, true), CancellationToken.None)).IsBroken);
    }

    [FfmpegFact]
    public async Task Inbox_names_by_date_and_sets_clutter_apart_when_asked()
    {
        using var temp = new TempFolder();
        await SampleFormats.EncodeAsync(temp, "inbox/clip.mkv", "mpeg4", seconds: 1);
        await SampleFormats.EncodeAsync(temp, "inbox/VID-20210615-WA0001.mp4", "mpeg4", seconds: 1);
        temp.Folder("target");
        var job = new InboxSettings { Inbox = temp.At("inbox"), TargetRoot = temp.At("target"), NamesByDate = true, SetsClutterAside = true }.Job;

        var result = await InboxSorter.RunAsync(job, TimeSpan.Zero, waitForSettle: false, 2, null, CancellationToken.None);

        Assert.Equal((1, 1, 0), (result.Sorted, result.SetAside, result.Broken));
        var files = temp.Snapshot("target").Keys;
        Assert.Contains(files, f => f.StartsWith("target/Gallery/Videos/2019/", StringComparison.Ordinal) && f.Contains("05 Jul 2019", StringComparison.Ordinal));
        Assert.Contains(files, f => f.StartsWith("target/Set aside/WhatsApp/", StringComparison.Ordinal) && f.EndsWith("VID-20210615-WA0001.mp4", StringComparison.Ordinal));
    }

    [Fact]
    public void Camcorder_cards_without_dcim_only_give_their_clips()
    {
        using var temp = new TempFolder();
        temp.Write("card/PRIVATE/AVCHD/BDMV/STREAM/00001.MTS", SampleFormats.Avchd(hasTimecodes: true));
        temp.Write("card/PRIVATE/AVCHD/BDMV/INDEX.BDM", [1]);

        Assert.Equal("00001.MTS", Assert.Single(ImportDevice.At(temp.At("card")).EnumerateFiles(CancellationToken.None)).Name);
    }

    private static byte[] ContentOf(string extension) => extension switch
    {
        "mkv" => SampleFormats.Matroska(),
        "avi" => SampleFormats.Avi(),
        "flv" => SampleFormats.Flv(),
        "wmv" => SampleFormats.Asf(),
        _ => SampleFormats.Avchd(hasTimecodes: extension == "m2ts")
    };

    private static Task<HealthReport> CheckStructureAsync(string path) =>
        HealthChecker.CheckAsync(path, FileTypeDetector.Detect(path), VerifyOptions.StructureOnly, CancellationToken.None);

    private static Task<ClutterKind> ClutterAsync(string path, FfmpegTools? blurDecoder = null) =>
        ClutterDetector.DetectAsync(path, FileTypeDetector.Detect(path), blurDecoder, CancellationToken.None);
}
