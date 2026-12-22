namespace MediaSorter.Core.Inbox;

public interface IInboxSchedule
{
    TimeSpan Interval { get; }
    bool PausesOnBattery { get; }
    Task RegisterAsync();
    Task RemoveAsync();
}
