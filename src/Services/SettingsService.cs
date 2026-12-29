using System.IO;
using System.Text.Json;
using PortMonitor.Models;

namespace PortMonitor.Services;

/// <summary>
/// 读写用户设置。
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;

    public SettingsService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var directory = Path.Combine(appData, "PortMonitor");
        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
    }

    public AppSettings Current { get; private set; } = AppSettings.CreateDefault();

    public event EventHandler<AppSettings>? SettingsChanged;

    public AppSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            Current = AppSettings.CreateDefault();
            Save(Current);
            return Current;
        }

        try
        {
            var json = File.ReadAllText(_settingsPath);
            Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? AppSettings.CreateDefault();
        }
        catch
        {
            Current = AppSettings.CreateDefault();
        }

        return Current;
    }

    public void Save(AppSettings settings)
    {
        Current = settings;
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsPath, json);
        SettingsChanged?.Invoke(this, settings);
    }

    public void ResetToDefault()
    {
        Save(AppSettings.CreateDefault());
    }
}
