using Microsoft.Win32;
using PortMonitor.Models;

namespace PortMonitor.Helpers;

/// <summary>
/// 检测 Windows 系统主题。
/// </summary>
internal static class WindowsThemeHelper
{
    internal static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            return value is int light && light == 1;
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsDarkTheme(ThemeMode mode) =>
        mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => !IsSystemLightTheme()
        };
}
