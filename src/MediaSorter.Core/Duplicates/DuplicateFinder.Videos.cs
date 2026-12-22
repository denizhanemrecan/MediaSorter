using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static partial class DuplicateFinder
{
    private const double DurationSlack = 0.25;
    private const double DurationSlackShare = 0.005;
    private const double MaxDurationSlack = 1;
    private const double LongestStillFrame = 3;
    private const double MinRoughMatch = 0.9;
    private const double LongestWindow = 0.6;
    private const int MinComparedMoments = 3;
    private const int MomentsThatAllowAMiss = 5;
    private static readonly TimeSpan SameShotTolerance = TimeSpan.FromSeconds(2);
    private static readonly double[] Moments = [0.08, 0.25, 0.42, 0.58, 0.75, 0.9];

    private sealed record Clip(DuplicateFile File, VideoInfo Video, DateTime? TakenAtUtc, ImageFingerprint? Middle = null);

    private sealed record ClipMatch(Clip A, Clip B, double Similarity);

    private static async Task<(List<DuplicateGroup> Same, List<DuplicateGroup> Similar)> CompareClipsAsync(List<Clip> all, FfmpegTools ffmpeg, SkipLog skips, int parallelism,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var candidates = PairsByDuration(all).SelectMany(p => new[] { p.A, p.B }).Distinct().ToList();
        var clips = await SelectAsync(candidates, async (clip, token) =>
            clip with { Middle = await MiddleOfAsync(clip, ffmpeg, token).ConfigureAwait(false) },
            c => c.File.Path, "Looking at videos", SkipStep.CompareLooks, skips, parallelism, progress, ct).ConfigureAwait(false);

        var pairs = PairsByDuration(clips).Where(p => p.A.Middle is { } a && p.B.Middle is { } b && a.RoughMatch(b) >= MinRoughMatch).ToList();
        var matches = await SelectAsync(pairs, async (pair, token) =>
            await CompareMomentsAsync(pair.A, pair.B, ffmpeg, token).ConfigureAwait(false) is { } similarity ? new ClipMatch(pair.A, pair.B, similarity) : null,
            p => p.A.File.Path, "Comparing videos", SkipStep.CompareLooks, skips, parallelism, progress, ct).ConfigureAwait(false);

        var toHash = matches.Where(m => m.A.Video.Codec == m.B.Video.Codec && m.A.Video.Width == m.B.Video.Width && m.A.Video.Height == m.B.Video.Height)
            .SelectMany(m => new[] { m.A, m.B }).Distinct().ToList();
        var hashed = await SelectAsync(toHash, async (clip, token) =>
            await ffmpeg.HashStreamsAsync(clip.File.Path, isAnimation: clip.File.Type.Kind == MediaKind.Photo, token).ConfigureAwait(false) is { } hash ? Tuple.Create(clip, hash) : null,
            c => c.File.Path, "Comparing video contents", SkipStep.CompareLooks, skips, Math.Max(1, parallelism / 2), progress, ct).ConfigureAwait(false);
        var same = hashed.GroupBy(t => (t.Item1.Video.Width, t.Item1.Video.Height, t.Item2), t => t.Item1.File)
            .Where(g => g.Count() > 1)
            .Select(ToSameContentGroup)
            .ToList();

        var extras = same.SelectMany(g => g.Extras).Select(f => f.Path).ToHashSet();
        return (same, GroupMatches(matches.Where(m => !extras.Contains(m.A.File.Path) && !extras.Contains(m.B.File.Path)).ToList()));
    }

    private static async Task<ImageFingerprint> MiddleOfAsync(Clip clip, FfmpegTools ffmpeg, CancellationToken ct)
    {
        double middle = clip.Video.Duration / 2;
        if ((await FramesAsync(clip, middle, null, ffmpeg, ct).ConfigureAwait(false)).FirstOrDefault() is { } frame)
            return frame;
        var shown = await FrameAtAsync(clip, middle, ffmpeg, ct).ConfigureAwait(false) ?? throw new SkipException(SkipReason.PictureUnreadable);
        return ImageFingerprint.Create(shown, clip.Video.Width, clip.Video.Height) ?? throw new SkipException(SkipReason.NearlyBlank);
    }

    private static List<DuplicateGroup> GroupMatches(List<ClipMatch> matches)
    {
        var similarity = new Dictionary<(string, string), double>();
        foreach (var match in matches)
        {
            similarity[(match.A.File.Path, match.B.File.Path)] = match.Similarity;
            similarity[(match.B.File.Path, match.A.File.Path)] = match.Similarity;
        }
        var clips = matches.SelectMany(m => new[] { m.A, m.B }).DistinctBy(c => c.File.Path)
            .OrderBy(c => c.File.IsDamaged)
            .ThenBy(c => c.File.Origin == PhotoOrigin.Upscaled)
            .ThenBy(c => c.Video.AudioCodec is null)
            .ThenByDescending(c => (long)c.Video.Width * c.Video.Height)
            .ThenByDescending(c => c.File.Origin == PhotoOrigin.Camera)
            .ThenByDescending(c => c.File.HasCaptureDate)
            .ThenByDescending(c => c.File.Size)
            .ThenBy(c => c.File.Path, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.File)
            .ToList();

        var groups = new List<DuplicateGroup>();
        var taken = new HashSet<string>();
        foreach (var best in clips)
        {
            if (taken.Contains(best.Path))
                continue;
            var extras = clips.Where(f => f != best && !taken.Contains(f.Path) && similarity.ContainsKey((best.Path, f.Path)))
                .Select(f => f with { Similarity = similarity[(best.Path, f.Path)] })
                .ToList();
            if (extras.Count == 0)
                continue;
            taken.Add(best.Path);
            taken.UnionWith(extras.Select(f => f.Path));
            groups.Add(ToSimilarGroup([best, .. extras], (a, b) => similarity.TryGetValue((a.Path, b.Path), out var s) ? s : null));
        }
        return groups.Where(g => g.Extras.Count > 0).ToList();
    }

    private static List<(Clip A, Clip B)> PairsByDuration(IEnumerable<Clip> clips)
    {
        var sorted = clips.OrderBy(c => c.Video.Duration).ThenBy(c => c.File.Path, StringComparer.Ordinal).ToList();
        var pairs = new List<(Clip, Clip)>();
        for (int i = 0; i < sorted.Count; i++)
            for (int j = i + 1; j < sorted.Count && sorted[j].Video.Duration - sorted[i].Video.Duration <= Math.Min(MaxDurationSlack, DurationSlack + DurationSlackShare * sorted[i].Video.Duration); j++)
                if (!AreSeparateRecordings(sorted[i], sorted[j]) && ImageFingerprint.HasSameShape(sorted[i].Video.Width, sorted[i].Video.Height, sorted[j].Video.Width, sorted[j].Video.Height))
                    pairs.Add((sorted[i], sorted[j]));
        return pairs;
    }

    private static bool AreSeparateRecordings(Clip a, Clip b) =>
        a.File.Origin == PhotoOrigin.Camera && b.File.Origin == PhotoOrigin.Camera
        && a.TakenAtUtc is { } x && b.TakenAtUtc is { } y && (x - y).Duration() > SameShotTolerance;

    private static async Task<double?> CompareMomentsAsync(Clip a, Clip b, FfmpegTools ffmpeg, CancellationToken ct)
    {
        var (slow, smooth) = a.Video.FrameRate <= b.Video.FrameRate ? (a, b) : (b, a);
        double duration = Math.Min(a.Video.Duration, b.Video.Duration);
        double window = Math.Min(LongestWindow, 0.1 + 3 / Math.Max(slow.Video.FrameRate, 1));
        int compared = 0, missed = 0;
        double sum = 0;
        foreach (var moment in Moments)
        {
            double at = moment * duration;
            if (await FrameAtAsync(slow, at, ffmpeg, ct).ConfigureAwait(false) is not { } shown)
                return null;
            if (ImageFingerprint.Create(shown, slow.Video.Width, slow.Video.Height) is not { } frame)
                continue;
            var around = await FramesAsync(smooth, Math.Max(0, at - window / 2), window, ffmpeg, ct).ConfigureAwait(false);
            if (!around.Exists(f => frame.Match(f) is not null))
            {
                if (await FrameAtAsync(smooth, at, ffmpeg, ct).ConfigureAwait(false) is not { } still)
                    return null;
                if (ImageFingerprint.Create(still, smooth.Video.Width, smooth.Video.Height) is { } same)
                    around.Add(same);
            }
            if (around.Count == 0)
                continue;
            compared++;
            if (around.Max(frame.Match) is { } best)
                sum += best;
            else if (++missed > 1)
                return null;
        }
        return compared < MinComparedMoments || missed > 0 && compared < MomentsThatAllowAMiss ? null : sum / (compared - missed);
    }

    private static async Task<byte[]?> FrameAtAsync(Clip clip, double at, FfmpegTools ffmpeg, CancellationToken ct)
    {
        const int frameBytes = ImageFingerprint.Side * ImageFingerprint.Side;
        var next = await ffmpeg.DecodeGrayFramesAsync(clip.File.Path, clip.File.Type.Format, at, null, ImageFingerprint.Side, ct).ConfigureAwait(false);
        if (next.Length >= frameBytes)
            return next[..frameBytes];
        double from = Math.Max(0, at - LongestStillFrame);
        var before = await ffmpeg.DecodeGrayFramesAsync(clip.File.Path, clip.File.Type.Format, from, at - from, ImageFingerprint.Side, ct).ConfigureAwait(false);
        return before.Length >= frameBytes ? before[^frameBytes..] : null;
    }

    private static async Task<List<ImageFingerprint>> FramesAsync(Clip clip, double at, double? window, FfmpegTools ffmpeg, CancellationToken ct)
    {
        const int frameBytes = ImageFingerprint.Side * ImageFingerprint.Side;
        var pixels = await ffmpeg.DecodeGrayFramesAsync(clip.File.Path, clip.File.Type.Format, at, window, ImageFingerprint.Side, ct).ConfigureAwait(false);
        return Enumerable.Range(0, pixels.Length / frameBytes)
            .Select(i => ImageFingerprint.Create(pixels.AsSpan(i * frameBytes, frameBytes), clip.Video.Width, clip.Video.Height))
            .OfType<ImageFingerprint>()
            .ToList();
    }

    private static async Task<Clip?> ReadClipAsync(DuplicateFile file, FfmpegTools ffmpeg, CancellationToken ct)
    {
        if (await ffmpeg.ReadVideoInfoAsync(file.Path, file.Size, ct).ConfigureAwait(false) is not { } video)
            throw new SkipException(SkipReason.PictureUnreadable);
        var traces = VideoTraces.Read(file.Path, video);
        var structure = await HealthChecker.CheckAsync(file.Path, file.Type, VerifyOptions.StructureOnly, ct).ConfigureAwait(false);
        return new Clip(file with { Width = video.Width, Height = video.Height, Video = video, Origin = traces.Origin, HasCaptureDate = traces.TakenAtUtc is not null, HasLocation = traces.HasLocation, IsDamaged = structure.IsBroken },
            video, traces.TakenAtUtc);
    }
}
