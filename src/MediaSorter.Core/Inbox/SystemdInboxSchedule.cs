using System.ComponentModel;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

public sealed class SystemdInboxSchedule(BackgroundCommand command, string? unitFolder = null) : IInboxSchedule
{
    private const string UnitName = "mediasorter-inbox";
    private const string TimerUnit = UnitName + ".timer";

    private readonly string _unitFolder = unitFolder ?? DefaultUnitFolder();

    public TimeSpan Interval => InboxSchedules.Interval;
    public bool PausesOnBattery => true;

    private string ServicePath => Path.Combine(_unitFolder, UnitName + ".service");
    private string TimerPath => Path.Combine(_unitFolder, TimerUnit);

    public async Task RegisterAsync()
    {
        await WriteUnitsAsync();
        await SystemctlAsync("daemon-reload");
        await SystemctlAsync("enable", "--now", TimerUnit);
    }

    public async Task RemoveAsync()
    {
        if (!File.Exists(TimerPath))
            return;
        await SystemctlAsync("disable", "--now", TimerUnit);
        File.Delete(TimerPath);
        File.Delete(ServicePath);
        await SystemctlAsync("daemon-reload");
    }

    internal async Task WriteUnitsAsync()
    {
        Directory.CreateDirectory(_unitFolder);
        await File.WriteAllTextAsync(ServicePath, ServiceDefinition());
        await File.WriteAllTextAsync(TimerPath, TimerDefinition());
    }

    private string ServiceDefinition() =>
        $"""
        [Unit]
        Description=Move new photos and videos from the MediaSorter inbox into the Gallery
        ConditionACPower=true

        [Service]
        Type=oneshot
        ExecStart={Quoted(command.Executable)} {command.Argument}
        Nice=19
        IOSchedulingClass=idle

        """;

    private string TimerDefinition() =>
        $"""
        [Unit]
        Description=Look at the MediaSorter inbox every {Interval.TotalMinutes:0} minutes

        [Timer]
        OnActiveSec=1min
        OnCalendar=*:0/{Interval.TotalMinutes:0}

        [Install]
        WantedBy=timers.target

        """;

    private static string Quoted(string path) =>
        "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%") + "\"";

    private static string DefaultUnitFolder()
    {
        var configured = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var config = string.IsNullOrEmpty(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : configured;
        return Path.Combine(config, "systemd", "user");
    }

    private static async Task SystemctlAsync(params string[] args)
    {
        try
        {
            var result = await ProcessRunner.RunAsync("systemctl", ["--user", .. args], null, CancellationToken.None);
            if (result.ExitCode != 0)
                throw new IOException($"systemd refused: {result.StdErr.Trim()}");
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Sorting by itself needs systemd, which this system does not have. Sort now still works.", ex);
        }
    }
}
