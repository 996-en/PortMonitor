using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PortMonitor.Models;
using PortMonitor.Services;

namespace PortMonitor.ViewModels;

/// <summary>
/// 设置页视图模型。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ThemeService _themeService;
    private readonly Action? _onRefreshSettingsChanged;
    private readonly Action? _onNavigateBack;
    private bool _isLoading;

    public SettingsViewModel(
        SettingsService settingsService,
        ThemeService themeService,
        Action? onRefreshSettingsChanged = null,
        Action? onNavigateBack = null)
    {
        _settingsService = settingsService;
        _themeService = themeService;
        _onRefreshSettingsChanged = onRefreshSettingsChanged;
        _onNavigateBack = onNavigateBack;
        LoadFromCurrent();
    }

    [ObservableProperty]
    private ThemeMode _themeMode;

    [ObservableProperty]
    private string _accentColor = "#2563EB";

    [ObservableProperty]
    private FontSizeOption _fontSize;

    [ObservableProperty]
    private int _autoRefreshIntervalSeconds;

    [ObservableProperty]
    private bool _autoRefreshEnabled;

    [ObservableProperty]
    private int _selectedTabIndex;

    public IReadOnlyList<string> AccentPresets { get; } = ["#2563EB", "#16A34A", "#9333EA", "#EA580C"];

    partial void OnThemeModeChanged(ThemeMode value) => Preview();
    partial void OnAccentColorChanged(string value) => Preview();
    partial void OnFontSizeChanged(FontSizeOption value) => Preview();

    [RelayCommand]
    private void SelectTab(string index) => SelectedTabIndex = int.Parse(index);

    [RelayCommand]
    private void SelectFontSize(string size)
    {
        FontSize = size switch
        {
            "Small" => FontSizeOption.Small,
            "Large" => FontSizeOption.Large,
            _ => FontSizeOption.Medium
        };
    }

    [RelayCommand]
    private void SelectAccent(string color) => AccentColor = color;

    [RelayCommand]
    private void SelectTheme(string mode)
    {
        ThemeMode = mode switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System
        };
    }

    [RelayCommand]
    private void SaveAndBack()
    {
        var settings = BuildSettings();
        _settingsService.Save(settings);
        _themeService.Apply(settings);
        _onRefreshSettingsChanged?.Invoke();
        _onNavigateBack?.Invoke();
    }

    [RelayCommand]
    private void Reset()
    {
        _settingsService.ResetToDefault();
        LoadFromCurrent();
        _themeService.Apply(_settingsService.Current);
        _onRefreshSettingsChanged?.Invoke();
    }

    [RelayCommand]
    private void CancelAndBack()
    {
        RestoreSavedTheme();
        _onNavigateBack?.Invoke();
    }

    public void LoadFromCurrent()
    {
        var settings = _settingsService.Current;
        _isLoading = true;
        try
        {
            ThemeMode = settings.ThemeMode;
            AccentColor = settings.AccentColor;
            FontSize = settings.FontSize;
            AutoRefreshIntervalSeconds = settings.AutoRefreshIntervalSeconds;
            AutoRefreshEnabled = settings.AutoRefreshEnabled;
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void RestoreSavedTheme()
    {
        LoadFromCurrent();
        _themeService.Apply(_settingsService.Current);
    }

    private void Preview()
    {
        if (!_isLoading)
        {
            _themeService.Apply(BuildSettings());
        }
    }

    private AppSettings BuildSettings() => new()
    {
        ThemeMode = ThemeMode,
        AccentColor = AccentColor,
        FontSize = FontSize,
        AutoRefreshIntervalSeconds = Math.Clamp(AutoRefreshIntervalSeconds, 2, 300),
        AutoRefreshEnabled = AutoRefreshEnabled
    };
}
