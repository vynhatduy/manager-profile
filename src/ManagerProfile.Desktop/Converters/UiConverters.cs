using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ManagerProfile.Desktop.Converters;

public sealed class StringToGeometryConverter : IValueConverter
{
    public static readonly StringToGeometryConverter Instance = new();
    private static readonly ConcurrentDictionary<string, Geometry> Cache = new(StringComparer.Ordinal);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string pathData || string.IsNullOrWhiteSpace(pathData))
        {
            return AvaloniaProperty.UnsetValue;
        }

        try
        {
            return Cache.GetOrAdd(pathData, static data => StreamGeometry.Parse(data));
        }
        catch
        {
            return AvaloniaProperty.UnsetValue;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class HexToBrushConverter : IValueConverter
{
    public static readonly HexToBrushConverter Instance = new();
    private static readonly ConcurrentDictionary<string, IBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
        {
            return AvaloniaProperty.UnsetValue;
        }

        try
        {
            return Cache.GetOrAdd(hex, static h => new SolidColorBrush(Color.Parse(h)));
        }
        catch
        {
            return AvaloniaProperty.UnsetValue;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DrawerWidthConverter : IValueConverter
{
    public static readonly DrawerWidthConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is double hostWidth && !double.IsNaN(hostWidth) && hostWidth > 0)
        {
            return Math.Clamp(hostWidth * 0.74, 620.0, 1080.0);
        }

        return 820.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
