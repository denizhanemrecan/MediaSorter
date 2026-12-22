using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

[SupportedOSPlatform("windows")]
public sealed class WindowsInboxSchedule(BackgroundCommand command) : IInboxSchedule
{
    public TimeSpan Interval => InboxSchedules.Interval;
    public bool PausesOnBattery => true;

    private static string TaskName => $"MediaSorter inbox ({Environment.UserName})";

    public async Task RegisterAsync()
    {
        var definition = Path.Combine(Path.GetTempPath(), $"mediasorter-inbox-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(definition, Definition().ToString(), Encoding.Unicode);
        try
        {
            await RunSchtasksAsync("/Create", "/F", "/TN", TaskName, "/XML", definition);
        }
        finally
        {
            File.Delete(definition);
        }
    }

    public Task RemoveAsync() => RunSchtasksAsync("/Delete", "/F", "/TN", TaskName);

    private static async Task RunSchtasksAsync(params string[] args)
    {
        var schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        var result = await ProcessRunner.RunAsync(schtasks, args, null, CancellationToken.None);
        if (result.ExitCode != 0)
            throw new IOException($"Windows Task Scheduler refused: {result.StdErr.Trim()}");
    }

    private XElement Definition()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var user = WindowsIdentity.GetCurrent().Name;
        return new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo",
                new XElement(ns + "Description", "Moves new photos and videos from the MediaSorter inbox into the Gallery.")),
            new XElement(ns + "Triggers",
                new XElement(ns + "TimeTrigger",
                    new XElement(ns + "Repetition", new XElement(ns + "Interval", $"PT{Interval.TotalMinutes:0}M")),
                    new XElement(ns + "StartBoundary", DateTime.Now.AddMinutes(1).ToString("s")))),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(ns + "UserId", user),
                    new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", true),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "StartWhenAvailable", true),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(ns + "Priority", 9)),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", command.Executable),
                    new XElement(ns + "Arguments", command.Argument))));
    }
}
