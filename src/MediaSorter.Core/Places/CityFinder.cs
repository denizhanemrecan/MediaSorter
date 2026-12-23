using System.Globalization;
using System.IO.Compression;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Places;

public sealed class CityFinder
{
    private const string ListName = "MediaSorter.Core.Places.cities.gz";
    private const double MaxDistanceKm = 50;
    private const double KmPerDegree = 111.195;
    private const double SmallestLongitudeScale = 0.01;

    private static readonly Lazy<CityFinder> BundledList = new(() => Read(typeof(CityFinder).Assembly.GetManifestResourceStream(ListName)!));

    private readonly record struct Town(double Latitude, double Longitude, string City);

    private readonly Dictionary<(int Latitude, int Longitude), List<Town>> _cells = [];

    private CityFinder()
    {
    }

    public static CityFinder Bundled => BundledList.Value;

    public static CityFinder Read(Stream compressed)
    {
        using var reader = new StreamReader(new GZipStream(compressed, CompressionMode.Decompress));
        var finder = new CityFinder();
        var cities = new List<string>();
        while (reader.ReadLine() is { Length: > 0 } city)
            cities.Add(city);
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            var parts = line.Split(' ');
            finder.Add(new Town(Number(parts[0]), Number(parts[1]), cities[int.Parse(parts[2], CultureInfo.InvariantCulture)]));
        }
        return finder;
    }

    public string? Find(MediaLocation location)
    {
        if (!(Math.Abs(location.Latitude) <= 90 && Math.Abs(location.Longitude) <= 180))
            return null;
        var (row, column) = CellOf(location.Latitude, location.Longitude);
        double scale = Math.Max(Math.Cos(double.DegreesToRadians(location.Latitude)), SmallestLongitudeScale);
        int reach = (int)Math.Min(180, Math.Ceiling(MaxDistanceKm / (KmPerDegree * scale)));

        string? nearest = null;
        double shortest = MaxDistanceKm;
        for (int r = row - 1; r <= row + 1; r++)
            for (int c = column - reach; c <= column + reach; c++)
                foreach (var town in _cells.GetValueOrDefault((r, Wrap(c))) ?? [])
                    if (DistanceKm(location, town) is var distance && distance < shortest)
                        (shortest, nearest) = (distance, town.City);
        return nearest;
    }

    private void Add(Town town)
    {
        var cell = CellOf(town.Latitude, town.Longitude);
        if (!_cells.TryGetValue(cell, out var towns))
            _cells[cell] = towns = [];
        towns.Add(town);
    }

    private static (int, int) CellOf(double latitude, double longitude) => ((int)Math.Floor(latitude), Wrap((int)Math.Floor(longitude)));

    private static int Wrap(int column) => ((column + 180) % 360 + 360) % 360 - 180;

    private static double DistanceKm(MediaLocation from, Town to)
    {
        double latitude = double.DegreesToRadians(from.Latitude), townLatitude = double.DegreesToRadians(to.Latitude);
        double alongLatitude = Math.Sin((townLatitude - latitude) / 2);
        double alongLongitude = Math.Sin(double.DegreesToRadians(to.Longitude - from.Longitude) / 2);
        double chord = alongLatitude * alongLatitude + Math.Cos(latitude) * Math.Cos(townLatitude) * alongLongitude * alongLongitude;
        return 2 * double.RadiansToDegrees(Math.Asin(Math.Min(1, Math.Sqrt(chord)))) * KmPerDegree;
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
