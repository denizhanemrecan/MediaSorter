using System.Text;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Tests;

public class FileTypeDetectorTests
{
    [Theory]
    [InlineData("GIF89a", MediaKind.Photo, ".gif")]
    [InlineData("RIFF....WEBP", MediaKind.Photo, ".webp")]
    [InlineData("RIFF....AVI ", MediaKind.Video, ".avi")]
    [InlineData("RIFF....WAVE", MediaKind.Unknown, "")]
    [InlineData("FUJIFILMCCD-RAW", MediaKind.Photo, ".raf")]
    [InlineData("\0\0\0\u0014ftypheic\0\0\0\0mif1", MediaKind.Photo, ".heic")]
    [InlineData("\0\0\0\u0014ftypavif\0\0\0\0mif1", MediaKind.Photo, ".avif")]
    [InlineData("\0\0\0\u0014ftypqt  \0\0\0\0qt  ", MediaKind.Video, ".mov")]
    [InlineData("\0\0\0\u0014ftyp3gp4\0\0\0\0isom", MediaKind.Video, ".3gp")]
    [InlineData("\0\0\0\u0014ftypisom\0\0\0\0mp41", MediaKind.Video, ".mp4")]
    [InlineData("\0\0\0\u0014ftypM4A \0\0\0\0isom", MediaKind.Unknown, ".m4a")]
    [InlineData("plain text, not media", MediaKind.Unknown, "")]
    [InlineData("ab", MediaKind.Unknown, "")]
    public void Detects_the_type_from_the_content(string header, MediaKind kind, string extension)
    {
        var type = FileTypeDetector.Detect(Encoding.Latin1.GetBytes(header));

        Assert.Equal(kind, type.Kind);
        Assert.Equal(extension, type.Extension);
    }

    [Fact]
    public void Ignores_a_misleading_extension()
    {
        using var temp = new TempFolder();
        var path = temp.Write("photo.png", SampleMedia.Jpeg());

        var type = FileTypeDetector.Detect(path);

        Assert.Equal("JPEG", type.Format);
        Assert.False(FileTypeDetector.ExtensionMatches(path, type));
    }

    [Theory]
    [InlineData("a.JPG")]
    [InlineData("a.jpeg")]
    [InlineData("a.jfif")]
    public void Accepts_every_common_spelling_of_an_extension(string name) =>
        Assert.True(FileTypeDetector.ExtensionMatches(name, new FileType(MediaKind.Photo, "JPEG", ".jpg")));

    [Fact]
    public void Tells_raw_photos_from_plain_tiff_by_extension()
    {
        using var temp = new TempFolder();
        byte[] tiff = [.. "II*\0"u8, 8, 0, 0, 0, 0, 0, 0, 0];

        Assert.Equal(".nef", FileTypeDetector.Detect(temp.Write("a.NEF", tiff)).Extension);
        Assert.Equal(".tif", FileTypeDetector.Detect(temp.Write("a.tiff", tiff)).Extension);
    }
}
