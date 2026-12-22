namespace MediaSorter.Core.Inbox;

public sealed record BackgroundCommand(string Executable, string Argument);

public static class InboxSchedules
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    public static IInboxSchedule ForThisSystem(BackgroundCommand command)
    {
        if (OperatingSystem.IsWindows())
            return new WindowsInboxSchedule(command);
        return OperatingSystem.IsMacOS() ? new LaunchAgentInboxSchedule(command) : new SystemdInboxSchedule(command);
    }
}
