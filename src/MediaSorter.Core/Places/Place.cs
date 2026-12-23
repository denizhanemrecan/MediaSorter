using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Places;

public enum PlaceKind
{
    City,
    FormatHasNoLocation,
    NoLocation,
    NoCityNearby
}

public sealed record Place(PlaceKind Kind, string City = "")
{
    public static Place Of(string path, FileType type)
    {
        if (MediaLocation.Read(path, type) is { } location)
            return CityFinder.Bundled.Find(location) is { } city ? new Place(PlaceKind.City, city) : new Place(PlaceKind.NoCityNearby);
        return new Place(FormatLimits.Lacks(type.Format, FormatFeature.Location) ? PlaceKind.FormatHasNoLocation : PlaceKind.NoLocation);
    }

    public string Explain(FileType type) => Kind switch
    {
        PlaceKind.City => "",
        PlaceKind.FormatHasNoLocation => $"no city folder: {type.Format} files can't hold a location",
        PlaceKind.NoLocation => "no city folder: no location in the file",
        _ => "no city folder: no city near the location"
    };
}
