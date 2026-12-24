using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace MediaSorter.App;

public enum AppScreen
{
    Start,
    Working,
    Review,
    Duplicates,
    People,
    Done
}

public sealed class ScreenMatch : IValueConverter
{
    public static readonly ScreenMatch Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => BindingOperations.DoNothing;
}
