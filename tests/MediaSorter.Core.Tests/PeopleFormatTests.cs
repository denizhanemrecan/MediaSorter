using MediaSorter.Core.Analysis;
using MediaSorter.Core.People;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public sealed class PeopleFormatTests(FaceModel model) : IClassFixture<FaceModel>
{
    private static readonly IReadOnlyDictionary<string, string> ExtensionOf = FileTypeDetector.KnownExtensions
        .Select(e => FormatSamples.For(e.TrimStart('.')))
        .DistinctBy(s => s.Format)
        .ToDictionary(s => s.Format, s => s.Sample);

    public static TheoryData<string> Formats => new(FileTypeDetector.KnownFormats.Keys);

    [FfmpegTheory]
    [MemberData(nameof(Formats))]
    public async Task Finds_and_groups_the_people_in_every_format(string format)
    {
        using var temp = new TempFolder();
        var extension = ExtensionOf[format];
        await FaceSamples.PairAsync(temp.At("scene.png"));
        var pair = Path.Combine(temp.Folder("in"), $"pair.{extension}");
        if (FormatSamples.IsVideo(extension))
            await new FormatSamples(temp).VideoAsync(extension, pair, half: false, lateScene: temp.At("scene.png"));
        else if (extension == "jxl")
            File.Copy(FaceSamples.PairAsJpegXl, pair);
        else
            await new FormatSamples(temp).PhotoAsync(extension, pair, half: false);
        File.Copy(FaceSamples.Man, temp.At("in", "man.jpg"));
        Assert.Equal(format, FileTypeDetector.Detect(pair).Format);

        var library = PeopleLibrary.Load(temp.At("people"));
        var result = await PeopleScan.RunAsync(library, [temp.At("in")], FfmpegTools.Locate(), model.Reader, null, CancellationToken.None);

        if (!await FfmpegSupport.ReadsAsync(format))
        {
            Assert.Equal((pair, SkipReason.PictureUnreadable, SkipStep.Faces), (Assert.Single(result.Skipped).Path, result.Skipped[0].Reason, result.Skipped[0].Step));
            return;
        }
        Assert.Empty(result.Skipped);
        Assert.Equal([2, 1], library.People.Select(p => p.Files.Count));
        var woman = Assert.Single(library.People[1].Faces);
        Assert.Equal(pair, woman.File.Path);
        Assert.InRange(woman.Face.Area.CenterX, 0.6f, 0.9f);
        Assert.NotNull(await FfmpegTools.Locate()!.RenderFaceAsync(pair, woman.File.Type, woman.Face.Moment, woman.Face.Area, 96, CancellationToken.None));
    }

    [FfmpegTheory]
    [MemberData(nameof(Formats))]
    public async Task Tells_why_faces_were_not_looked_for_when_in_use(string format)
    {
        using var temp = new TempFolder();
        var sample = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Samples")).First(f => FileTypeDetector.Detect(f).Format == format);
        var busy = temp.Write("in/busy" + Path.GetExtension(sample), File.ReadAllBytes(sample));
        PeopleScanResult result;
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = await PeopleScan.RunAsync(PeopleLibrary.Load(temp.At("people")), [temp.At("in")], FfmpegTools.Locate(), model.Reader, null, CancellationToken.None);

        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((busy, SkipReason.InUse, SkipStep.Faces), (skipped.Path, skipped.Reason, skipped.Step));
    }
}

public sealed class FaceModel : IDisposable
{
    public FaceReader Reader { get; } = new(FaceReader.Locate()!);

    public void Dispose() => Reader.Dispose();
}

internal static class FaceSamples
{
    public static string Man => At("man.jpg");
    public static string Woman => At("woman.jpg");
    public static string PairAsJpegXl => At("both.jxl");

    public static Task PairAsync(string path) => RunAsync("-i", Man, "-i", Woman, "-filter_complex", "hstack", "-frames:v", "1", path);

    public static async Task RunAsync(params string[] args)
    {
        var result = await FfmpegTools.Locate()!.RunFfmpegAsync(["-v", "error", "-y", .. args], CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    private static string At(string name) => Path.Combine(AppContext.BaseDirectory, "Faces", name);
}
