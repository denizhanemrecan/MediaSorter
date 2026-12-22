using System.Globalization;
using System.Text.RegularExpressions;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

internal static class FfmpegSupport
{
    private const int FirstMajorWithHeic = 7;

    public static async Task<bool> ReadsAsync(string format) => format switch
    {
        "HEIC" => !await IsOlderThanAsync(FirstMajorWithHeic),
        "JXL" => (await RunAsync("-decoders")).Contains("libjxl", StringComparison.Ordinal),
        _ => true
    };

    public static async Task<bool> RepairsAsync(string format) =>
        await ReadsAsync(format) && (format != "AVIF" || (await RunAsync("-decoders")).Contains("libdav1d", StringComparison.Ordinal));

    private static async Task<bool> IsOlderThanAsync(int major) =>
        Regex.Match(await RunAsync("-version"), @"version n?(\d+)\.") is { Success: true } version && int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture) < major;

    public static async Task<string> DescribeUnreadableAsync(string format, params string[] paths)
    {
        var unreadable = new List<string>();
        foreach (var path in paths)
            unreadable.Add($"{Path.GetFileName(path)}: decodes {await FfmpegTools.Locate()!.DecodeGrayAsync(path, format, 32, CancellationToken.None) is { HasErrors: false }}, pixels {await FfmpegTools.Locate()!.HashPixelsAsync(path, format, CancellationToken.None) is not null}");
        return string.Join("; ", unreadable);
    }

    private static async Task<string> RunAsync(string option) =>
        (await FfmpegTools.Locate()!.RunFfmpegAsync([option], CancellationToken.None)).StdOut;
}
