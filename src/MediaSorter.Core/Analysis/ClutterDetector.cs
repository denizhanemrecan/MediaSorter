using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Analysis;

public static partial class ClutterDetector
{
    private const double BlurryFrom = 0.42;
    private const int HeadBytes = 16 * 1024;

    private static readonly HashSet<(int Short, int Long)> PhoneScreens =
    [
        (640, 960), (640, 1136), (750, 1334), (828, 1792), (1080, 1920), (1125, 2436), (1170, 2532), (1179, 2556),
        (1206, 2622), (1242, 2208), (1242, 2688), (1284, 2778), (1290, 2796), (1320, 2868),
        (720, 1280), (720, 1600), (1080, 2220), (1080, 2280), (1080, 2340), (1080, 2400), (1440, 2560), (1440, 2960),
        (1440, 3040), (1440, 3088), (1440, 3120), (1440, 3200)
    ];

    public static async Task<ClutterKind> DetectAsync(string path, FileType type, FfmpegTools? blurDecoder, CancellationToken ct)
    {
        if (type.Kind == MediaKind.Unknown)
            return ClutterKind.None;
        if (FromPath(path) is var named and not ClutterKind.None)
            return named;
        if (type.Kind != MediaKind.Photo || UpscaleName().IsMatch(Path.GetFileNameWithoutExtension(path)))
            return ClutterKind.None;
        if (await LooksLikeScreenshotAsync(path, type, ct).ConfigureAwait(false))
            return ClutterKind.Screenshot;
        return blurDecoder is not null && await IsBlurryAsync(path, type, blurDecoder, ct).ConfigureAwait(false)
            ? ClutterKind.Blurry
            : ClutterKind.None;
    }

    public static ClutterKind FromPath(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).Normalize(NormalizationForm.FormC);
        if (WhatsAppName().IsMatch(name))
            return ClutterKind.WhatsApp;
        if (ScreenshotName().IsMatch(name))
            return ClutterKind.Screenshot;

        var folders = (Path.GetDirectoryName(path) ?? "").Normalize(NormalizationForm.FormC)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (folders.Any(f => ScreenshotFolder().IsMatch(f)))
            return ClutterKind.Screenshot;
        return folders.Any(f => WhatsAppFolder().IsMatch(f)) ? ClutterKind.WhatsApp : ClutterKind.None;
    }

    private static async Task<bool> LooksLikeScreenshotAsync(string path, FileType type, CancellationToken ct)
    {
        var head = new byte[HeadBytes];
        int read;
        await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous))
            read = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return HasScreenshotMarker(head.AsSpan(0, read)) || type.Format == "PNG" && HasPhoneScreenSize(head.AsSpan(0, read));
    }

    private static bool HasScreenshotMarker(ReadOnlySpan<byte> head) => head.IndexOf("ASCII\0\0\0Screenshot"u8) >= 0;

    private static bool HasPhoneScreenSize(ReadOnlySpan<byte> png)
    {
        if (png.Length < 24)
            return false;
        int width = BinaryPrimitives.ReadInt32BigEndian(png[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        return PhoneScreens.Contains((Math.Min(width, height), Math.Max(width, height)));
    }

    private static async Task<bool> IsBlurryAsync(string path, FileType type, FfmpegTools ffmpeg, CancellationToken ct)
    {
        var image = await ffmpeg.DecodeGrayAsync(path, type.Format, BlurEstimator.Side, ct).ConfigureAwait(false);
        return image is { HasErrors: false }
               && Math.Min(image.Width, image.Height) >= BlurEstimator.Side
               && BlurEstimator.Estimate(image.Pixels) >= BlurryFrom;
    }

    [GeneratedRegex(@"(?<!\d)\d{8}-WA\d{4}|^WhatsApp (Image|Video|Görsel|Resim|Animated)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppName();

    [GeneratedRegex(@"screen[-_ ]?(shot|cap|record)|RPReplay|ekran[-_ ]?(g[öo]r[üu]nt[üu]|resmi|al[ıi]nt[ıi]|kayd[ıi])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenshotName();

    [GeneratedRegex(@"^(screen ?shots?|ekran görüntüleri)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenshotFolder();

    [GeneratedRegex(@"^WhatsApp( Images| Video| Animated Gifs| Stickers)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppFolder();

    [GeneratedRegex(@"[-_ ](enhanced|upscaled?|x\d{1,2})(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UpscaleName();
}
