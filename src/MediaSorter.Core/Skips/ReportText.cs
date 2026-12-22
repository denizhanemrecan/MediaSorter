using System.Text.RegularExpressions;

namespace MediaSorter.Core.Skips;

public static partial class ReportText
{
    private const int MaxLength = 160;
    private const int ShortestTellingName = 3;

    public static string WithoutPersonalData(SkippedFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Detail) || NamesOf(file.Path).Any(name => file.Detail.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return "";
        var text = file.Detail.ReplaceLineEndings("\n").Split('\n')[0];
        text = DecoderAddress().Replace(text, "[$1]");
        text = PersonalNumbers().Replace(Quoted().Replace(text, "'…'"), "…");
        if (LooksLikeAddress().IsMatch(text))
            return "";
        text = text.Replace('|', ' ').Replace('`', '\'').Trim();
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }

    private static IEnumerable<string> NamesOf(string path) =>
        path.Split('/', '\\')
            .SelectMany(part => new[] { part, Path.GetFileNameWithoutExtension(part) })
            .Concat([Environment.UserName, Environment.MachineName])
            .Where(name => name.Length >= ShortestTellingName);

    [GeneratedRegex(@"\[(\w+) @ [0-9A-Fa-fx]+\]")]
    private static partial Regex DecoderAddress();

    [GeneratedRegex("""(?<!\w)'[^']*'|"[^"]*"|“[^”]*”|‘[^’]*’""")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\d{4}[-:./]\d{1,2}[-:./]\d{1,2}|\d{1,2}[-:./]\d{1,2}[-:./]\d{4}|\d{1,2}:\d{2}(:\d{2})?|[-+]?\d{1,3}\.\d{3,}|(?<![0-9A-Fa-fx])\d{8,}")]
    private static partial Regex PersonalNumbers();

    [GeneratedRegex(@"[/\\@]|\b[A-Za-z]:|\.[A-Za-z][A-Za-z0-9]{1,4}\b")]
    private static partial Regex LooksLikeAddress();
}
