using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MediaSorter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                CrashLog.Write(ex);
        };
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var log = CrashLog.Write(e.Exception);
        MessageBox.Show(
            $"{e.Exception.Message}\n\nThe operation was stopped; the app keeps running.\nDetails: {log}",
            "MediaSorter error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
