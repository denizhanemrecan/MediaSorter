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

    private static async Task<bool> IsOlderThanAsync(int major) =>
        Regex.Match(await RunAsync("-version"), @"version n?(\d+)\.") is { Success: true } version && int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture) < major;

    private static async Task<string> RunAsync(string option) =>
        (await FfmpegTools.Locate()!.RunFfmpegAsync([option], CancellationToken.None)).StdOut;
}
