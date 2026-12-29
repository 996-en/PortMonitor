using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PortMonitor.Helpers;
using PortMonitor.Models;

namespace PortMonitor.Services;

/// <summary>
/// 应用浅色/深色主题与强调色。
/// </summary>
public sealed class ThemeService
{
    private readonly SettingsService _settingsService;
    private ResourceDictionary? _colorDictionary;

    public ThemeService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _settingsService.SettingsChanged += (_, settings) => Apply(settings);
        SystemEventsHelper.SystemThemeChanged += () => Apply(_settingsService.Current);
    }

    public void Apply(AppSettings settings)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var isDark = WindowsThemeHelper.IsDarkTheme(settings.ThemeMode);
        var themePath = isDark
            ? "Themes/DarkTheme.xaml"
            : "Themes/LightTheme.xaml";

        if (_colorDictionary is not null)
        {
            app.Resources.MergedDictionaries.Remove(_colorDictionary);
        }

        _colorDictionary = new ResourceDictionary { Source = new Uri(themePath, UriKind.Relative) };
        app.Resources.MergedDictionaries.Insert(0, _colorDictionary);

        ApplyAccentColor(settings.AccentColor);
        ApplyFontSize(settings.FontSize);
    }

    private static void ApplyAccentColor(string accentHex)
    {
        if (!TryParseColor(accentHex, out var accent))
        {
            return;
        }

        var hover = Darken(accent, 0.12);
        Application.Current.Resources["PrimaryBrush"] = new SolidColorBrush(accent);
        Application.Current.Resources["PrimaryHoverBrush"] = new SolidColorBrush(hover);
        Application.Current.Resources["PrimaryColor"] = accent;
        Application.Current.Resources["PrimaryHoverColor"] = hover;
    }

    private static void ApplyFontSize(FontSizeOption option)
    {
        var size = option switch
        {
            FontSizeOption.Small => 12.0,
            FontSizeOption.Large => 15.0,
            _ => 13.0
        };

        Application.Current.Resources["BaseFontSize"] = size;
    }

    private static bool TryParseColor(string hex, out Color color)
    {
        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex)!;
            return true;
        }
        catch
        {
            color = default;
            return false;
        }
    }

    private static Color Darken(Color color, double amount)
    {
        return Color.FromRgb(
            (byte)(color.R * (1 - amount)),
            (byte)(color.G * (1 - amount)),
            (byte)(color.B * (1 - amount)));
    }
}

/// <summary>
/// 监听系统主题变化。
/// </summary>
internal static class SystemEventsHelper
{
    internal static event Action? SystemThemeChanged;

    static SystemEventsHelper()
    {
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
            {
                SystemThemeChanged?.Invoke();
            }
        };
    }
}
