using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace MediaSorter.App.Tests;

public sealed class HeadlessApp : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    public static ConcurrentQueue<string> BindingProblems { get; } = [];

    public static AppBuilder BuildAvaloniaApp()
    {
        Logger.Sink = new BindingProblemSink();
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHarfBuzz()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
    }

    public Task RunAsync(Func<Task> test) => _session.Dispatch(async () =>
    {
        await test();
        return true;
    }, CancellationToken.None);

    public static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}");
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task CaptureAsync(Window window, string name)
    {
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("MEDIASORTER_SCREENSHOTS") is { Length: > 0 } folder)
            frame.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"), new PngBitmapEncoderOptions());
    }

    public void Dispose() => _session.Dispose();

    private sealed class BindingProblemSink : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => area == LogArea.Binding && level >= LogEventLevel.Warning;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => BindingProblems.Enqueue(messageTemplate);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) =>
            BindingProblems.Enqueue($"{messageTemplate} | {string.Join(" | ", propertyValues)}");
    }
}
