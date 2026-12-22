namespace MediaSorter.Core.Analysis;

public enum ClutterKind
{
    None,
    Screenshot,
    WhatsApp,
    Blurry
}

public static class ClutterText
{
    public static readonly IReadOnlyList<ClutterKind> Kinds = [ClutterKind.Screenshot, ClutterKind.WhatsApp, ClutterKind.Blurry];

    public static string Describe(this ClutterKind kind) => kind switch
    {
        ClutterKind.Screenshot => "screenshot",
        ClutterKind.WhatsApp => "WhatsApp",
        ClutterKind.Blurry => "maybe blurry",
        _ => ""
    };

    public static string FolderName(this ClutterKind kind) => kind switch
    {
        ClutterKind.Screenshot => "Screenshots",
        ClutterKind.WhatsApp => "WhatsApp",
        ClutterKind.Blurry => "Maybe blurry",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
