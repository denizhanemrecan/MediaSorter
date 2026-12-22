namespace MediaSorter.Core.Tools;

public static class PathRules
{
    public static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static readonly StringComparer Comparer = StringComparer.FromComparison(Comparison);
}
