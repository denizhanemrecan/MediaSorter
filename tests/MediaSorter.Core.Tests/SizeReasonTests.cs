using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class SizeReasonTests
{
    [FfmpegFact]
    public async Task Compression_and_saving_again_are_told_apart()
    {
        using var temp = new TempFolder();
        var ffmpeg = FfmpegTools.Locate()!;
        await RunAsync("-f", "lavfi", "-i", "testsrc2=size=1200x904,noise=alls=24:allf=t,gblur=sigma=1.2", "-frames:v", "1", temp.At("scene.png"));
        await RunAsync("-i", temp.At("scene.png"), "-q:v", "3", temp.At("fine.jpg"));
        await RunAsync("-i", temp.At("fine.jpg"), "-q:v", "14", temp.At("small.jpg"));
        await RunAsync("-i", temp.At("small.jpg"), "-q:v", "3", temp.At("again.jpg"));
        var fine = Read(temp.At("fine.jpg"));
        var small = Read(temp.At("small.jpg"));
        var again = Read(temp.At("again.jpg"));

        Assert.True(fine.Makeup!.Jpeg!.Quality > small.Makeup!.Jpeg!.Quality);
        Assert.False(await WasSavedFromAsync(fine, small));
        Assert.True(await WasSavedFromAsync(again, small));
        Assert.False(await WasSavedFromAsync(small, fine));
        Assert.Contains("compressed more", SizeReason.Explain(small, fine, DuplicateKind.Similar).Summary);
        Assert.Contains("compressed less", SizeReason.Explain(fine, small, DuplicateKind.Similar).Summary);
        Assert.Contains("adds size, not real detail", SizeReason.Explain(fine with { Origin = PhotoOrigin.Edited }, small with { Origin = PhotoOrigin.Camera }, DuplicateKind.Similar).Summary);
        Assert.Contains("adds no detail", SizeReason.Explain(again with { SavedFrom = [small.Path] }, small, DuplicateKind.Similar).Summary);

        File.Delete(fine.Path);
        File.Delete(temp.At("scene.png"));
        var report = await DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [temp.Root], TargetRoot = temp.Root }, null, CancellationToken.None);
        var group = Assert.Single(report.Similar);
        Assert.Equal(small.Path, group.Keep.Path);
        Assert.True(Assert.Single(group.Extras).WasSavedFrom(group.Keep));

        async Task RunAsync(params string[] args) => Assert.Equal(0, (await ffmpeg.RunFfmpegAsync(["-v", "error", .. args], CancellationToken.None)).ExitCode);

        Task<bool> WasSavedFromAsync(DuplicateFile file, DuplicateFile source) =>
            ResaveDetector.WasSavedFromAsync(file.Path, file.Makeup!.Jpeg!, source.Makeup!.Jpeg!, ffmpeg, CancellationToken.None);
    }

    [Fact]
    public void Data_that_is_not_the_picture_is_named()
    {
        using var temp = new TempFolder();
        var plain = Write(temp, "plain.jpg", SampleMedia.Jpeg());
        var withInfo = Write(temp, "info.jpg", SampleMedia.CameraJpeg(new DateTime(2020, 5, 4)));
        var withVideo = Write(temp, "motion.jpg", [.. SampleMedia.Jpeg(), .. SampleMedia.Mp4(DateTime.UnixEpoch), .. new byte[4000]]);
        var withPicture = Write(temp, "hdr.jpg", [.. SampleMedia.Jpeg(), .. SampleMedia.Jpeg(seed: 2), .. SampleMedia.Jpeg(seed: 3)]);

        Assert.Equal((plain.Size, 0, 0), (plain.Makeup!.PictureBytes, plain.Makeup.InfoBytes, plain.Makeup.ExtraBytes));
        Assert.Equal(plain.Makeup.PictureBytes, withInfo.Makeup!.PictureBytes);
        Assert.Contains("more data about the photo", Explain(withInfo));
        Assert.Contains("it also holds a short video", Explain(withVideo));
        Assert.Contains("it also holds a second picture", Explain(withPicture));
        Assert.Contains("the kept one also holds a short video", SizeReason.Explain(plain, withVideo, DuplicateKind.Similar).Summary);

        string Explain(DuplicateFile file) => SizeReason.Explain(file, plain, DuplicateKind.Similar).Summary;
    }

    [Fact]
    public void Pixels_and_format_are_named()
    {
        using var temp = new TempFolder();
        var large = Write(temp, "large.png", SampleMedia.Png(width: 640, height: 480)) with { Width = 640, Height = 480 };
        var small = Write(temp, "small.png", SampleMedia.Png()) with { Width = 160, Height = 120 };

        Assert.Contains("fewer pixels (160×120 instead of 640×480)", SizeReason.Explain(small, large, DuplicateKind.Similar).Summary);
        Assert.Contains("the picture is exactly the same", SizeReason.Explain(small, large, DuplicateKind.SamePixels).Summary);
    }

    [Fact]
    public void A_camera_file_saved_from_a_smaller_copy_is_not_proven_original()
    {
        var camera = new DuplicateFile("a.jpg", "", 2, DateTime.UnixEpoch, FileType.Unknown, 400, 300, Origin: PhotoOrigin.Camera) { SavedFrom = ["b.jpg"] };

        Assert.False(OriginalVerdict.Judge([camera, camera with { Path = "b.jpg", Origin = PhotoOrigin.Unknown, SavedFrom = [] }]).IsStrong);
    }

    private static DuplicateFile Write(TempFolder temp, string name, byte[] content)
    {
        temp.Write(name, content);
        return Read(temp.At(name));
    }

    private static DuplicateFile Read(string path)
    {
        var type = FileTypeDetector.Detect(path);
        return new DuplicateFile(path, "", new FileInfo(path).Length, DateTime.UnixEpoch, type) { Makeup = PhotoMakeup.Read(path, type) };
    }
}
