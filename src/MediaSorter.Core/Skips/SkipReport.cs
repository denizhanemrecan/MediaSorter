using System.Runtime.InteropServices;
using System.Text;

namespace MediaSorter.Core.Skips;

public sealed record SkipReport(string Title, string Body)
{
    private const string NewIssuePage = "https://github.com/denizhanemrecan/MediaSorter/issues/new";
    private const int MaxLinkLength = 6000;
    private const int MaxFormatsInTitle = 3;

    private sealed record Row(SkipStep Step, string Format, SkipReason Reason, string Detail, int Count);

    public required Uri IssuePage { get; init; }

    public static bool IsUseful(IEnumerable<SkippedFile> files) => files.Any(IsForTheDeveloper);

    public static SkipReport Create(IEnumerable<SkippedFile> files)
    {
        var rows = files.Where(IsForTheDeveloper)
            .GroupBy(f => (f.Step, f.Format, f.Reason, Detail: ReportText.WithoutPersonalData(f)))
            .Select(g => new Row(g.Key.Step, g.Key.Format, g.Key.Reason, g.Key.Detail, g.Count()))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Step).ThenBy(r => r.Format, StringComparer.Ordinal).ThenBy(r => r.Detail, StringComparer.Ordinal)
            .ToList();
        var formats = rows.Select(r => r.Format).Distinct().ToList();
        var title = $"Skipped files: {string.Join(", ", formats.Take(MaxFormatsInTitle))}{(formats.Count > MaxFormatsInTitle ? " and more" : "")}";
        return new SkipReport(title, BodyOf(rows, rows.Count)) { IssuePage = LinkTo(title, rows) };
    }

    private static bool IsForTheDeveloper(SkippedFile file) => file.Reason is not (SkipReason.NeedsFfmpeg or SkipReason.NearlyBlank or SkipReason.Empty);

    private static Uri LinkTo(string title, List<Row> rows)
    {
        for (int shown = rows.Count; ; shown /= 2)
        {
            var link = $"{NewIssuePage}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(BodyOf(rows, shown))}";
            if (link.Length <= MaxLinkLength || shown == 0)
                return new Uri(link);
        }
    }

    private static string BodyOf(List<Row> rows, int shown)
    {
        var body = new StringBuilder();
        body.Append("MediaSorter skipped these files.\n\n");
        body.Append("| Step | Format | Reason | Detail | Files |\n| --- | --- | --- | --- | --- |\n");
        foreach (var row in rows.Take(shown))
            body.Append($"| {row.Step} | {row.Format} | {row.Reason} | {row.Detail} | {row.Count} |\n");
        if (shown < rows.Count)
            body.Append($"\n{rows.Count - shown} more rows did not fit.\n");
        body.Append($"\nMediaSorter {Version}, {SystemName}\n");
        return body.ToString();
    }

    private static string Version => typeof(SkipReport).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    private static string SystemName =>
        $"{(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux")} {Environment.OSVersion.Version} {RuntimeInformation.OSArchitecture}";
}
