using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;

namespace MediaSorter.Core.Tests;

public class OriginalVerdictTests
{
    private static readonly DateTime Shot = new(2020, 5, 4, 17, 31, 30);

    [Theory]
    [InlineData(PhotoOrigin.Edited, 4000)]
    [InlineData(PhotoOrigin.WhatsApp, 1600)]
    [InlineData(PhotoOrigin.Unknown, 4000)]
    [InlineData(PhotoOrigin.Upscaled, 8000)]
    public void The_only_camera_photo_is_the_original(PhotoOrigin other, int otherWidth)
    {
        var camera = Photo("camera.jpg", PhotoOrigin.Camera, 4000);

        var verdict = OriginalVerdict.Judge([Photo("other.jpg", other, otherWidth), camera]);

        Assert.True(verdict.IsStrong);
        Assert.Equal(camera, verdict.Original);
    }

    [Fact]
    public void Conflicting_or_missing_evidence_is_not_certain()
    {
        var camera = Photo("camera.jpg", PhotoOrigin.Camera, 4000);

        Assert.False(OriginalVerdict.Judge([Photo("a.jpg", PhotoOrigin.WhatsApp, 1600), Photo("b.jpg", PhotoOrigin.WhatsApp, 1600)]).IsStrong);
        Assert.False(OriginalVerdict.Judge([camera, Photo("second.jpg", PhotoOrigin.Camera, 4000)]).IsStrong);
        Assert.False(OriginalVerdict.Judge([camera, Photo("larger.jpg", PhotoOrigin.Unknown, 6000)]).IsStrong);
        Assert.False(OriginalVerdict.Judge([camera with { IsDamaged = true }, Photo("a.jpg", PhotoOrigin.Unknown, 4000)]).IsStrong);
    }

    [Fact]
    public void Traces_tell_camera_files_from_edits_and_copies()
    {
        using var temp = new TempFolder();
        Assert.Equal(PhotoOrigin.Camera, OriginOf(temp, "IMG_2081.jpg", SampleMedia.CameraJpeg(Shot)));
        Assert.Equal(PhotoOrigin.Edited, OriginOf(temp, "IMG_E2081.jpg", SampleMedia.CameraJpeg(Shot)));
        Assert.Equal(PhotoOrigin.Edited, OriginOf(temp, "later.jpg", SampleMedia.CameraJpeg(Shot, savedAt: Shot.AddDays(4))));
        Assert.Equal(PhotoOrigin.Edited, OriginOf(temp, "software.jpg", SampleMedia.CameraJpeg(Shot, software: "Snapseed 2.0")));
        Assert.Equal(PhotoOrigin.PartialCameraInfo, OriginOf(temp, "partial.jpg", SampleMedia.CameraJpeg(Shot, complete: false)));
        Assert.Equal(PhotoOrigin.Upscaled, OriginOf(temp, "a_enhanced.jpg", SampleMedia.CameraJpeg(Shot)));
        Assert.Equal(PhotoOrigin.WhatsApp, OriginOf(temp, "IMG-20180122-WA0027.jpg", SampleMedia.Jpeg()));
        Assert.Equal(PhotoOrigin.Unknown, OriginOf(temp, "plain.jpg", SampleMedia.Jpeg(Shot)));
    }

    private static PhotoOrigin OriginOf(TempFolder temp, string name, byte[] content)
    {
        temp.Write(name, content);
        return PhotoTraces.Read(temp.At(name), FileTypeDetector.Detect(temp.At(name))).Origin;
    }

    private static DuplicateFile Photo(string name, PhotoOrigin origin, int width) =>
        new(name, "", 1, Shot, FileType.Unknown, width, width * 3 / 4, Origin: origin);
}
