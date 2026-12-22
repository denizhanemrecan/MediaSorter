namespace MediaSorter.App;

public interface IReportDelivery
{
    Task<bool> OpenPageAsync(Uri page);
    Task CopyAsync(string text);
}
