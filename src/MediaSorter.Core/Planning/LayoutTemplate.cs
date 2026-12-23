using System.Globalization;
using System.Text.RegularExpressions;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Planning;

public static partial class LayoutTemplate
{
    public const string Default = "{Year}/{Kind}/{Month}";
    public const string BySource = "{Source}/{Year}/{Kind}/{Month}";
    public const string KindFirst = "{Kind}/{Year}/{Month}";

    private const string City = "{City}";

    public static readonly IReadOnlyList<string> Presets = [Default, BySource, KindFirst, "{Year}/{Month}/{Kind}", "{Year}/{Kind}"];

    public static readonly IReadOnlyList<string> Tokens = ["{Year}", "{Month}", "{MonthNum}", "{MonthName}", "{Day}", "{Kind}", "{Source}", "{Format}", City];

    private const string ReservedCharacters = "<>:\"/\\|?*";

    public static string Expand(string template, DateTime date, MediaKind kind, DateSource source, string format, string city = "")
    {
        var expanded = TokenPattern().Replace(template, m => m.Groups[1].Value.ToLowerInvariant() switch
        {
            "year" => date.Year.ToString(CultureInfo.InvariantCulture),
            "month" => date.ToString("MM MMMM", CultureInfo.InvariantCulture),
            "monthnum" => date.ToString("MM", CultureInfo.InvariantCulture),
            "monthname" => date.ToString("MMMM", CultureInfo.InvariantCulture),
            "day" => date.ToString("dd", CultureInfo.InvariantCulture),
            "kind" => kind == MediaKind.Video ? "Videos" : "Photos",
            "source" => source == DateSource.FileSystem ? "Modified" : "Taken",
            "format" => format,
            "city" => Sanitize(city),
            _ => m.Value
        });

        var parts = expanded.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Sanitize)
            .Where(p => p.Length > 0);
        return Path.Combine(parts.ToArray());
    }

    public static string? Validate(string template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return "Template is empty.";
        foreach (Match m in TokenPattern().Matches(template))
            if (!Tokens.Contains(m.Value, StringComparer.OrdinalIgnoreCase))
                return $"Unknown token {m.Value}.";
        if (Path.IsPathRooted(template) || template.Contains(".."))
            return "Template must be a relative path.";
        return null;
    }

    public static bool UsesCity(string template) => template.Contains(City, StringComparison.OrdinalIgnoreCase);

    public static string WithCity(string template)
    {
        if (UsesCity(template) || Validate(template) is not null)
            return template;
        var folders = template.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).ToList();
        int month = folders.FindLastIndex(f => f.Contains("{Month", StringComparison.OrdinalIgnoreCase));
        folders.Insert(month < 0 ? folders.Count : month + 1, City);
        return string.Join('/', folders);
    }

    internal static string Sanitize(string segment) =>
        new string(segment.Select(c => c < ' ' || ReservedCharacters.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex TokenPattern();
}
