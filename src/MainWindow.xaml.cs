using System.Windows;
using System.ComponentModel;
using PortMonitor.ViewModels;

namespace PortMonitor;

/// <summary>
/// 主窗口，单窗口内切换主页面与设置页。
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        StateChanged += OnStateChanged;
        UpdateWindowChrome();
    }

    private void OnStateChanged(object? sender, EventArgs e) => UpdateWindowChrome();

    private void UpdateWindowChrome()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.BorderThickness = new Thickness(0);
            TitleBarBorder.CornerRadius = new CornerRadius(0);
            MaximizeButton.SetResourceReference(StyleProperty, "TitleBarRestoreButton");
        }
        else
        {
            RootBorder.CornerRadius = new CornerRadius(12);
            RootBorder.BorderThickness = new Thickness(1);
            TitleBarBorder.CornerRadius = new CornerRadius(12, 12, 0, 0);
            MaximizeButton.SetResourceReference(StyleProperty, "TitleBarMaximizeButton");
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            await viewModel.LoadedCommand.ExecuteAsync(null);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.Dispose();
        }
    }

    private bool _closing;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing || DataContext is not MainViewModel viewModel || !viewModel.HasPendingWinNatRestore)
            return;

        e.Cancel = true;
        var choice = MessageBox.Show(
            "本程序暂停的 WinNAT 尚未恢复。\n\n选择“是”先恢复后退出；选择“否”保持 WinNAT 停止并退出；选择“取消”返回程序。",
            "WinNAT 尚未恢复", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return;
        if (choice == MessageBoxResult.Yes)
        {
            await viewModel.RestoreWinNatForCloseAsync();
            if (viewModel.HasPendingWinNatRestore) return;
        }
        _closing = true;
        Close();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
