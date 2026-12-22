using System.Xml.Linq;
using MediaSorter.Core.Inbox;

namespace MediaSorter.Core.Tests;

public sealed class ScheduleTests
{
    private static readonly BackgroundCommand Command = new("/opt/Media Sorter/100%/MediaSorter", "--inbox-run");

    [Fact]
    public async Task Systemd_units_run_the_app_quietly_and_only_on_mains_power()
    {
        using var temp = new TempFolder();
        await new SystemdInboxSchedule(Command, temp.Root).WriteUnitsAsync();

        var service = await File.ReadAllLinesAsync(temp.At("mediasorter-inbox.service"));
        var timer = await File.ReadAllLinesAsync(temp.At("mediasorter-inbox.timer"));
        Assert.Contains("ExecStart=\"/opt/Media Sorter/100%%/MediaSorter\" --inbox-run", service);
        Assert.Contains("ConditionACPower=true", service);
        Assert.Contains("OnCalendar=*:0/15", timer);
        Assert.Contains("WantedBy=timers.target", timer);
    }

    [Fact]
    public async Task Launch_agent_runs_the_app_every_fifteen_minutes()
    {
        using var temp = new TempFolder();
        await new LaunchAgentInboxSchedule(Command, temp.Root).WriteAgentAsync();

        var text = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(temp.Root)));
        var entries = XDocument.Parse(text).Root!.Element("dict")!.Elements().ToList();
        XElement ValueOf(string key) => entries[entries.FindIndex(e => e.Name == "key" && e.Value == key) + 1];
        Assert.Equal([Command.Executable, Command.Argument], ValueOf("ProgramArguments").Elements().Select(e => e.Value));
        Assert.Equal("900", ValueOf("StartInterval").Value);
    }

    [Fact]
    public async Task The_system_accepts_the_schedule_and_lets_it_go()
    {
        if (Environment.GetEnvironmentVariable("MEDIASORTER_TEST_SCHEDULE") != "1")
            return;
        var harmless = OperatingSystem.IsWindows() ? "C:\\Windows\\System32\\whoami.exe" : "/usr/bin/true";
        var schedule = InboxSchedules.ForThisSystem(new BackgroundCommand(harmless, "/all"));
        await schedule.RegisterAsync();
        await schedule.RegisterAsync();
        await schedule.RemoveAsync();
    }

    [Fact]
    public void Each_system_gets_its_own_schedule()
    {
        var expected = OperatingSystem.IsWindows() ? typeof(WindowsInboxSchedule)
            : OperatingSystem.IsMacOS() ? typeof(LaunchAgentInboxSchedule)
            : typeof(SystemdInboxSchedule);
        Assert.IsType(expected, InboxSchedules.ForThisSystem(Command));
    }
}
