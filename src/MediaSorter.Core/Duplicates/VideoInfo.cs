using System.Globalization;
using System.Text.Json;

namespace MediaSorter.Core.Duplicates;

public sealed record VideoInfo(double Duration, int Width, int Height, double FrameRate, string Codec, long VideoBitRate, string? AudioCodec, long AudioBitRate)
{
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    private const double SameLengthSeconds = 0.1;
    private const double SameLengthFrames = 2.5;

    public bool IsShorterThan(VideoInfo other) =>
        other.Duration - Duration > Math.Max(SameLengthSeconds, SameLengthFrames / Math.Max(1, Math.Min(FrameRate, other.FrameRate)));

    public bool IsLivePhotoPart => Tags.ContainsKey("com.apple.quicktime.content.identifier");

    public string CodecName => Codec switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "av1" => "AV1",
        "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2",
        _ => Codec.ToUpperInvariant()
    };

    public static VideoInfo? Parse(string json, long fileSize)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var list) || !root.TryGetProperty("format", out var format))
            return null;
        var streams = list.EnumerateArray().ToList();
        var video = streams.FirstOrDefault(s => Text(s, "codec_type") == "video" && !(s.TryGetProperty("disposition", out var d) && Number(d, "attached_pic") == 1));
        if (video.ValueKind != JsonValueKind.Object)
            return null;

        double frameRate = Ratio(Text(video, "avg_frame_rate"));
        double duration = FirstPositive(Number(video, "duration"), Number(format, "duration"), frameRate > 0 ? Number(video, "nb_read_packets") / frameRate : 0);
        int width = (int)Number(video, "width"), height = (int)Number(video, "height");
        if (duration <= 0 || width <= 0 || height <= 0)
            return null;
        if (IsTurned(video))
            (width, height) = (height, width);

        var audio = streams.FirstOrDefault(s => Text(s, "codec_type") == "audio");
        bool hasAudio = audio.ValueKind == JsonValueKind.Object;
        long audioBits = hasAudio ? (long)Number(audio, "bit_rate") : 0;
        long videoBits = (long)FirstPositive(Number(video, "bit_rate"), fileSize * 8 / duration - audioBits);
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var owner in new[] { format, video })
            if (owner.TryGetProperty("tags", out var own))
                foreach (var tag in own.EnumerateObject())
                    tags.TryAdd(tag.Name, tag.Value.ToString());
        return new VideoInfo(duration, width, height, frameRate, Text(video, "codec_name"), videoBits, hasAudio ? Text(audio, "codec_name") : null, audioBits) { Tags = tags };
    }

    private static bool IsTurned(JsonElement video) =>
        video.TryGetProperty("side_data_list", out var sideData)
        && sideData.EnumerateArray().Any(s => Math.Abs(Number(s, "rotation")) % 180 == 90);

    private static double FirstPositive(params double[] values) => values.FirstOrDefault(v => v > 0);

    private static string Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.ToString() : "";

    private static double Number(JsonElement element, string name) =>
        double.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static double Ratio(string text)
    {
        var parts = text.Split('/');
        return parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var a) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var b) && b > 0 ? a / b : 0;
    }
}
