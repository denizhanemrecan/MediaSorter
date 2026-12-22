using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Skips;

public sealed record ReportSettings(bool OffersReports = true)
{
    private static string SettingsPath => Path.Combine(AppFolder.Path, "reports.json");

    public static ReportSettings Load() => JsonFile.Read<ReportSettings>(SettingsPath) ?? new();
    public void Save() => JsonFile.Write(SettingsPath, this);
}
