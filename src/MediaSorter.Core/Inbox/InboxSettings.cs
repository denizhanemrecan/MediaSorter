using System.Text.Json;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

public sealed record InboxSettings
{
    public string Inbox { get; init; } = "";
    public string TargetRoot { get; init; } = "";
    public bool Enabled { get; init; }
    public bool NamesByDate { get; init; }
    public bool CityFolders { get; init; }
    public bool SetsClutterAside { get; init; }

    private static readonly HashSet<ClutterKind> CertainClutter = [ClutterKind.Screenshot, ClutterKind.WhatsApp];

    private static string SettingsPath => Path.Combine(AppFolder.Path, "inbox.json");
    private static string ReportPath => Path.Combine(AppFolder.Path, "inbox-last-run.json");

    public InboxJob Job => new(Inbox, TargetRoot) { Naming = NamesByDate ? new FileNaming() : null, CityFolders = CityFolders, SetAside = SetsClutterAside ? CertainClutter : new HashSet<ClutterKind>() };

    public static InboxSettings Load() => Read<InboxSettings>(SettingsPath) ?? new();
    public void Save() => Write(SettingsPath, this);

    public static InboxReport? LastReport() => Read<InboxReport>(ReportPath);
    public static void Save(InboxReport report) => Write(ReportPath, report);

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value));
        File.Move(temp, path, overwrite: true);
    }
}

public sealed record InboxReport(DateTime At, InboxResult Result);
