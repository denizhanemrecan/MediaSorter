namespace MediaSorter.App;

public interface IFolderAccess
{
    Task<string?> PickOneAsync(string title);
    Task<IReadOnlyList<string>> PickManyAsync(string title);
    Task OpenAsync(string folder);
}
