using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PortMonitor.Models;

namespace PortMonitor.Converters;

public sealed class StateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var state = value?.ToString() ?? string.Empty;
        var key = state switch
        {
            "监听" => "BadgeListenBrush",
            "已建立" => "BadgeEstablishedBrush",
            "Docker 映射" => "BadgeDockerBrush",
            _ => "BadgeDefaultBrush"
        };

        return Application.Current.TryFindResource(key) as Brush
               ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class FontSizeOptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is FontSizeOption option)
        {
            return option switch
            {
                FontSizeOption.Small => "小",
                FontSizeOption.Large => "大",
                _ => "中"
            };
        }

        return "中";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
