namespace MediaSorter.Core.Inbox;

public interface IInboxSchedule
{
    TimeSpan Interval { get; }
    Task RegisterAsync();
    Task RemoveAsync();
}
