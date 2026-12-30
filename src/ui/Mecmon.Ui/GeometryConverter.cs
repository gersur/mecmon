using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Mecmon.Ui;

public sealed class GeometryConverter : IValueConverter
{
    public static readonly GeometryConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is string data && data.Length > 0 ? Geometry.Parse(data) : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
