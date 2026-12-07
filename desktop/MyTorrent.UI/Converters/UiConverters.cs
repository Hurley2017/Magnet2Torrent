using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MyTorrent.UI.Converters;

public sealed class HexColorToBrushConverter : IValueConverter
{
    public static readonly HexColorToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && Color.TryParse(hex, out var color))
            return new SolidColorBrush(color);
        return Brushes.Transparent;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ProviderStatusToBrushConverter : IValueConverter
{
    public static readonly ProviderStatusToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return (value as string) switch
        {
            "ok" => new SolidColorBrush(Color.Parse("#22C55E")),
            "empty" => new SolidColorBrush(Color.Parse("#71717A")),
            "loading" => new SolidColorBrush(Color.Parse("#3B82F6")),
            _ => new SolidColorBrush(Color.Parse("#EF4444"))
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StringEqualsConverter : IValueConverter
{
    public static readonly StringEqualsConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class IntEqualsMultiConverter : IMultiValueConverter
{
    public static readonly IntEqualsMultiConverter Instance = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count >= 2 && values[0] is int a && values[1] is int b)
            return a == b;
        return false;
    }
}
