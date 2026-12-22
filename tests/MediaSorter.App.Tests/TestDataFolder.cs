using System.Runtime.CompilerServices;

namespace MediaSorter.App.Tests;

internal static class TestDataFolder
{
    [ModuleInitializer]
    internal static void KeepUserSettingsOut() =>
        Environment.SetEnvironmentVariable("MEDIASORTER_DATA", Directory.CreateTempSubdirectory("mediasorter-data-").FullName);
}
