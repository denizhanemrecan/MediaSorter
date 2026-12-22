namespace MediaSorter.Core.Planning;

internal sealed record JournalEntry(string Operation, string Source, string Destination)
{
    public const string Copy = "copy";
    public const string Move = "move";

    private const string EscapedSuffix = "-escaped";
    private static readonly char[] Separators = ['\t', '\n', '\r'];

    public string Format() => Source.IndexOfAny(Separators) < 0 && Destination.IndexOfAny(Separators) < 0
        ? $"{Operation}\t{Source}\t{Destination}"
        : $"{Operation}{EscapedSuffix}\t{Uri.EscapeDataString(Source)}\t{Uri.EscapeDataString(Destination)}";

    public static JournalEntry? Parse(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length != 3)
            return null;
        return parts[0].EndsWith(EscapedSuffix, StringComparison.Ordinal)
            ? new JournalEntry(parts[0][..^EscapedSuffix.Length], Uri.UnescapeDataString(parts[1]), Uri.UnescapeDataString(parts[2]))
            : new JournalEntry(parts[0], parts[1], parts[2]);
    }
}
