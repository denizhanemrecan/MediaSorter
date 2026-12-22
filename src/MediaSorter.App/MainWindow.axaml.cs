using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MediaSorter.Core.Import;
using MediaSorter.Core.Inbox;

namespace MediaSorter.App;

public partial class MainWindow : Window
{
    private static readonly TimeSpan DeviceLookInterval = TimeSpan.FromSeconds(3);

    private readonly ListBox _logList;

    public MainViewModel ViewModel { get; }

    public MainWindow() : this(ImportDevice.FindConnected)
    {
    }

    public MainWindow(Func<IReadOnlyList<ImportDevice>> findDevices, IReportDelivery? reportDelivery = null)
    {
        AvaloniaXamlLoader.Load(this);
        _logList = this.GetControl<ListBox>("LogList");
        var background = new BackgroundCommand(Environment.ProcessPath ?? "", Program.BackgroundRunArgument);
        ViewModel = new MainViewModel(new WindowFolderAccess(this), InboxSchedules.ForThisSystem(background), findDevices, reportDelivery ?? new WindowReportDelivery(this));
        DataContext = ViewModel;
        ViewModel.LogLines.CollectionChanged += ScrollToLastLogLine;

        AddHandler(DragDrop.DragOverEvent, (_, e) => ShowDropTarget(e));
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Classes.Set("dropping", false));
        AddHandler(DragDrop.DropEvent, (_, e) => TakeDroppedFolders(e));
        if (OperatingSystem.IsWindows())
            WindowsTitleBar.UseSurfaceColor(this);
        LookForDevicesWhileActive();
    }

    private void LookForDevicesWhileActive()
    {
        var timer = new DispatcherTimer(DeviceLookInterval, DispatcherPriority.Background, (_, _) => _ = ViewModel.LookForDevicesAsync());
        timer.Stop();
        Activated += (_, _) =>
        {
            _ = ViewModel.LookForDevicesAsync();
            timer.Start();
        };
        Deactivated += (_, _) => timer.Stop();
        Closed += (_, _) => timer.Stop();
    }

    private void ScrollToLastLogLine(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && ViewModel.IsLogOpen)
            _logList.ScrollIntoView(ViewModel.LogLines.Count - 1);
    }

    private void ShowDropTarget(DragEventArgs e)
    {
        bool hasFiles = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects &= hasFiles ? DragDropEffects.Link | DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        Classes.Set("dropping", hasFiles);
    }

    private void TakeDroppedFolders(DragEventArgs e)
    {
        Classes.Set("dropping", false);
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths is { Count: > 0 } && !ViewModel.IsBusy)
            ViewModel.AddSources(paths);
    }
}
