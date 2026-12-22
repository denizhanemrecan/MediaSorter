using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace MediaSorter.App;

public sealed class WindowFolderAccess(TopLevel window) : IFolderAccess
{
    public async Task<string?> PickOneAsync(string title) => (await PickAsync(title, allowMultiple: false)).FirstOrDefault();

    public Task<IReadOnlyList<string>> PickManyAsync(string title) => PickAsync(title, allowMultiple: true);

    public async Task OpenAsync(string folder)
    {
        if (Directory.Exists(folder))
            await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }

    private async Task<IReadOnlyList<string>> PickAsync(string title, bool allowMultiple)
    {
        var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = allowMultiple });
        return picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }
}
