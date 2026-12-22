namespace MediaSorter.Core.Duplicates;

internal static class VideoSizeReason
{
    private const double SamePixelsTolerance = 1.02;
    private const double SameRateTolerance = 1.1;
    private const double SameDurationTolerance = 0.25;
    private const double SameLengthTolerance = 0.05;

    public static string FindCause(DuplicateFile file, DuplicateFile kept, DuplicateKind kind, bool larger)
    {
        VideoInfo video = file.Video!, keptVideo = kept.Video!;
        bool sameFormat = file.Type.Format == kept.Type.Format;
        if (kind == DuplicateKind.SamePixels)
            return $"{(sameFormat ? "only the file info differs" : $"{file.Type.Format} instead of {kept.Type.Format}")}, picture and sound are exactly the same";

        double pixels = (double)video.Width * video.Height, keptPixels = (double)keptVideo.Width * keptVideo.Height;
        if (larger && pixels > keptPixels * SamePixelsTolerance)
            return $"more pixels ({Resolution(video)} instead of {Resolution(keptVideo)}){(file.Origin == PhotoOrigin.Upscaled ? ", but upscaling adds no real detail" : "")}";
        if (!larger && keptPixels > pixels * SamePixelsTolerance)
            return $"fewer pixels ({Resolution(video)} instead of {Resolution(keptVideo)})";

        var rates = $"{BitRate(video.VideoBitRate)}, the kept one {BitRate(keptVideo.VideoBitRate)}";
        if (larger && kept.Origin == PhotoOrigin.Camera && file.Origin is PhotoOrigin.Edited or PhotoOrigin.Converted && video.VideoBitRate > keptVideo.VideoBitRate * SameRateTolerance)
            return $"saved again at a higher bit rate ({rates}), which adds size, not real detail";

        int sign = larger ? 1 : -1;
        if (Ratio(video.AudioBitRate, keptVideo.AudioBitRate, larger) > SameRateTolerance && sign * (video.AudioBitRate - keptVideo.AudioBitRate) > sign * (video.VideoBitRate - keptVideo.VideoBitRate))
            return $"{(larger ? "larger" : "smaller")} sound track ({BitRate(video.AudioBitRate)}, the kept one {BitRate(keptVideo.AudioBitRate)}), the picture is not the reason";
        if (video.Codec != keptVideo.Codec)
            return $"{video.CodecName} instead of {keptVideo.CodecName} ({rates}), so size alone does not show which one looks better";
        if (Ratio(video.FrameRate, keptVideo.FrameRate, larger) > SameRateTolerance)
            return $"{(larger ? "more" : "fewer")} frames per second ({video.FrameRate:0.#} instead of {keptVideo.FrameRate:0.#})";
        if (Ratio(video.VideoBitRate, keptVideo.VideoBitRate, larger) > SameRateTolerance)
            return larger ? $"compressed less ({rates})" : $"compressed more ({rates}), which costs fine detail";
        double seconds = video.Duration - keptVideo.Duration;
        return Math.Abs(seconds) > SameLengthTolerance && seconds > 0 == larger
            ? $"runs {Math.Abs(seconds):N2} s {(larger ? "longer" : "shorter")}"
            : "same compression, the rest is other data in the file";
    }

    public static string DescribeDifferences(DuplicateFile file, DuplicateFile kept)
    {
        double longer = file.Video!.Duration - kept.Video!.Duration;
        return DescribeSound(file, kept) + (Math.Abs(longer) > SameDurationTolerance ? $". It is {Math.Abs(longer):N1} s {(longer > 0 ? "longer" : "shorter")}" : "") + (file.Video.IsLivePhotoPart ? ". It is the moving part of a Live Photo" : "");
    }

    private static string DescribeSound(DuplicateFile file, DuplicateFile kept) => (file.Video!.AudioCodec, kept.Video!.AudioCodec) switch
    {
        (null, not null) => ". It has no sound",
        (not null, null) => ". It has sound, the kept one does not",
        _ => ""
    };

    public static string DescribeKept(DuplicateFile file) => $"{file.Type.Format}, {file.Video!.CodecName}, {BitRate(file.Video.VideoBitRate)}";

    public static string Describe(DuplicateFile file)
    {
        var video = file.Video!;
        var sound = video.AudioCodec is null ? "no sound" : $"sound {video.AudioCodec.ToUpperInvariant()} {BitRate(video.AudioBitRate)}";
        return $"{DescribeKept(file)}, {Resolution(video)}, {video.FrameRate:0.#} frames per second, {video.Duration:N1} s, {sound}";
    }

    private static double Ratio(double value, double kept, bool larger) => larger ? value / Math.Max(kept, 1e-3) : kept / Math.Max(value, 1e-3);

    private static string Resolution(VideoInfo video) => $"{video.Width}×{video.Height}";

    private static string BitRate(long bits) => bits >= 1_000_000 ? $"{bits / 1e6:N1} Mbit/s" : bits > 0 ? $"{bits / 1e3:N0} kbit/s" : "unknown rate";
}
