using Avalonia;
using MediaSorter.Core.Inbox;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public static class Program
{
    public const string BackgroundRunArgument = "--inbox-run";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains(BackgroundRunArgument))
            return RunInboxInBackground();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    private static int RunInboxInBackground()
    {
        LowPriority.Apply();
        var settings = InboxSettings.Load();
        if (!settings.Enabled)
            return 0;
        try
        {
            var result = InboxSorter.RunAsync(settings.Job, InboxSorter.BackgroundSettle, waitForSettle: false, maxParallelism: 1, progress: null, CancellationToken.None)
                .GetAwaiter().GetResult();
            InboxSettings.Save(new InboxReport(DateTime.Now, result));
            return result.Problem is null ? 0 : 1;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            InboxSettings.Save(new InboxReport(DateTime.Now, new InboxResult(Problem: ex.Message)));
            return 1;
        }
    }
}
