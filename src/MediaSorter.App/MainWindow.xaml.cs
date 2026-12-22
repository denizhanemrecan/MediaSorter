using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MediaSorter.App;

public partial class MainWindow : Window
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCaptionColor = 35;

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => UseDarkTitleBar();
        ViewModel.ApplyCommandLine(Environment.GetCommandLineArgs().Skip(1).ToArray());
        ((INotifyCollectionChanged)LogList.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && LogList.Items.Count > 0)
                LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        };
    }

    protected override void OnDragEnter(DragEventArgs e) => ShowDropTarget(e, true);
    protected override void OnDragOver(DragEventArgs e) => ShowDropTarget(e, true);
    protected override void OnDragLeave(DragEventArgs e) => ShowDropTarget(e, false);

    protected override void OnDrop(DragEventArgs e)
    {
        ShowDropTarget(e, false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && !ViewModel.IsBusy)
            ViewModel.AddSources(paths);
    }

    private void ShowDropTarget(DragEventArgs e, bool active)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
        bool highlight = active && files;
        DropOutline.Stroke = (Brush)FindResource(highlight ? "Accent" : "StrongBorder");
        DropOutline.Fill = (Brush)FindResource(highlight ? "AccentSoft" : "Surface");
    }

    private void UseDarkTitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int enabled = 1;
        DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref enabled, sizeof(int));
        int caption = 0x00201C1A;
        DwmSetWindowAttribute(hwnd, DwmCaptionColor, ref caption, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
