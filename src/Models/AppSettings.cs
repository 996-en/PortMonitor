namespace PortMonitor.Models;

/// <summary>
/// 主题模式。
/// </summary>
public enum ThemeMode
{
    Light,
    Dark,
    System
}

/// <summary>
/// 字体大小选项。
/// </summary>
public enum FontSizeOption
{
    Small,
    Medium,
    Large
}

/// <summary>
/// 应用设置（持久化到 settings.json）。
/// </summary>
public sealed class AppSettings
{
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;
    public string AccentColor { get; set; } = "#2563EB";
    public FontSizeOption FontSize { get; set; } = FontSizeOption.Medium;
    public int AutoRefreshIntervalSeconds { get; set; } = 5;
    public bool AutoRefreshEnabled { get; set; } = true;

    public static AppSettings CreateDefault() => new();
}
