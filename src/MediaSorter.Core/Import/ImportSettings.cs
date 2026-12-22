using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Import;

public sealed record ImportSettings(string TargetRoot)
{
    private static string SettingsPath => Path.Combine(AppFolder.Path, "import.json");

    public static ImportSettings? Load() => JsonFile.Read<ImportSettings>(SettingsPath);
    public void Save() => JsonFile.Write(SettingsPath, this);
}
