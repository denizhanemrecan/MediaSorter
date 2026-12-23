using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Places;
using MediaSorter.Core.Planning;

namespace MediaSorter.App;

public sealed partial class MainViewModel
{
    private const string ExampleCity = "Istanbul";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Template), nameof(LayoutPreview))]
    private bool _cityFolders;

    public bool IsSortingByCity => _plan is { } plan && LayoutTemplate.UsesCity(plan.Options.Template) && plan.Places.Any();

    public string CityNote
    {
        get
        {
            var places = _plan?.Places.ToList() ?? [];
            var cities = places.Where(p => p.Place.Kind == PlaceKind.City).Select(p => p.Place.City).Distinct().ToList();
            var found = cities.Count switch
            {
                0 => "No file has a location that leads to a city.",
                1 => $"City folder: {cities[0]}.",
                _ => $"{cities.Count} city folders, like {cities[0]} and {cities[1]}."
            };
            int unplaced = places.Count(p => p.Place.Kind is PlaceKind.NoLocation or PlaceKind.NoCityNearby);
            var limited = places.Where(p => p.Place.Kind == PlaceKind.FormatHasNoLocation).ToList();
            var formats = string.Join(", ", limited.Select(p => p.Type.Format).Distinct().Order());
            return found
                   + (unplaced > 0 ? $" {Count(unplaced, "file", "files")} without a known place." : "")
                   + (limited.Count > 0 ? $" {Count(limited.Count, "file", "files")} in a format that can't hold a location ({formats})." : "")
                   + (unplaced + limited.Count > 0 ? " These get no city folder." : "");
        }
    }
}
