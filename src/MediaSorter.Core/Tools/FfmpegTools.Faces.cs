using System.Globalization;
using System.Runtime.CompilerServices;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.People;

namespace MediaSorter.Core.Tools;

public sealed record PictureAt(RgbPicture Picture, double? Moment);

public sealed partial class FfmpegTools
{
    private const double SecondsPerSampledPicture = 6;
    private const int FewestSampledPictures = 3;
    private const int MostSampledPictures = 12;
    private const double RoomAroundFace = 1.6;

    public async IAsyncEnumerable<PictureAt> SamplePicturesAsync(string path, FileType type, int longSide, [EnumeratorCancellation] CancellationToken ct)
    {
        var filter = $"scale='min({longSide},iw)':'min({longSide},ih)':force_original_aspect_ratio=decrease,format=rgb24";
        bool found = false;
        foreach (var moment in await MomentsAsync(path, type, ct).ConfigureAwait(false))
        {
            if (await ReadPictureAsync(path, type, filter, moment, ct).ConfigureAwait(false) is not { } picture)
                continue;
            found = true;
            yield return new PictureAt(picture, moment);
        }
        if (!found && await ReadPictureAsync(path, type, filter, null, ct).ConfigureAwait(false) is { } still)
            yield return new PictureAt(still, null);
    }

    public async Task<byte[]?> RenderFaceAsync(string path, FileType type, double? moment, FaceArea area, int side, CancellationToken ct)
    {
        var size = Invariant($"min(min(iw,ih),{RoomAroundFace}*max(iw*{area.Width},ih*{area.Height}))");
        var filter = Invariant($"crop=w='{size}':h='{size}':x='clip(iw*{area.CenterX}-ow/2,0,iw-ow)':y='clip(ih*{area.CenterY}-oh/2,0,ih-oh)',scale={side}:{side}");
        foreach (var input in await InputsAtAsync(path, type, filter, moment, ct).ConfigureAwait(false))
        {
            var r = await DecodeFrameAsync(["-v", "error", .. input.Args, "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "-"], ct, input.Stdin, binaryStdout: true).ConfigureAwait(false);
            if (r.StdOutBytes is { Length: > 0 } png)
                return png;
        }
        return null;
    }

    private async Task<IReadOnlyList<double>> MomentsAsync(string path, FileType type, CancellationToken ct)
    {
        if (type.Kind != MediaKind.Video && !Animation.IsAnimated(path, type))
            return [];
        if (DurationIn(await ProbeDurationAsync(path, ct).ConfigureAwait(false)) is not { } duration)
            return [];
        int count = Math.Clamp((int)(duration / SecondsPerSampledPicture), FewestSampledPictures, MostSampledPictures);
        return [.. Enumerable.Range(0, count).Select(i => Math.Round(duration * (i + 0.5) / count, 3))];
    }

    private async Task<RgbPicture?> ReadPictureAsync(string path, FileType type, string filter, double? moment, CancellationToken ct)
    {
        foreach (var input in await InputsAtAsync(path, type, filter, moment, ct).ConfigureAwait(false))
        {
            var r = await DecodeFrameAsync(["-v", "error", "-threads", "1", .. input.Args, "-frames:v", "1", "-c:v", "ppm", "-f", "image2pipe", "-"], ct, input.Stdin, binaryStdout: true).ConfigureAwait(false);
            if (r.StdOutBytes is { } pixmap && RgbPicture.FromPortablePixmap(pixmap) is { } picture)
                return picture;
        }
        return null;
    }

    private static async Task<IReadOnlyList<FrameInput>> InputsAtAsync(string path, FileType type, string filter, double? moment, CancellationToken ct) => moment is { } seconds
        ? [new FrameInput(["-ss", Invariant($"{seconds:0.###}"), "-noaccurate_seek", "-i", path, "-map", "0:V:0", "-vf", filter])]
        : await FrameInputsAsync(path, type.Format, filter, 0, ct).ConfigureAwait(false);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
