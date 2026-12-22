using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace MediaSorter.App;

public sealed class WindowReportDelivery(TopLevel window) : IReportDelivery
{
    public Task<bool> OpenPageAsync(Uri page) => window.Launcher.LaunchUriAsync(page);

    public Task CopyAsync(string text) => window.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;
}
