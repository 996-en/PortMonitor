namespace PortMonitor;

/// <summary>
/// 全局服务容器。
/// </summary>
public static class AppServices
{
    public static Services.SettingsService Settings { get; } = new();
    public static Services.ThemeService Theme { get; private set; } = null!;

    public static void Initialize()
    {
        Settings.Load();
        Theme = new Services.ThemeService(Settings);
        Theme.Apply(Settings.Current);
    }
}
