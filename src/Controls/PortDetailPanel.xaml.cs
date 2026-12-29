using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PortMonitor.Models;

namespace PortMonitor.Controls;

public partial class PortDetailPanel : UserControl
{
    public static readonly DependencyProperty DetailPortProperty =
        DependencyProperty.Register(
            nameof(DetailPort),
            typeof(PortOccupancyInfo),
            typeof(PortDetailPanel),
            new PropertyMetadata(null));

    public static readonly RoutedEvent OpenFolderRequestedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(OpenFolderRequested),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(PortDetailPanel));

    public PortDetailPanel()
    {
        InitializeComponent();
    }

    public PortOccupancyInfo? DetailPort
    {
        get => (PortOccupancyInfo?)GetValue(DetailPortProperty);
        set => SetValue(DetailPortProperty, value);
    }

    public event RoutedEventHandler OpenFolderRequested
    {
        add => AddHandler(OpenFolderRequestedEvent, value);
        remove => RemoveHandler(OpenFolderRequestedEvent, value);
    }

    private void OnOpenFolderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
        {
            return;
        }

        e.Handled = true;
        if (DetailPort is not { HasCopyablePath: true })
        {
            return;
        }

        var path = DetailPort.ProcessPath;
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MessageBox.Show(
                "无法找到该进程所在文件夹。",
                "无法打开",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{directory}\"",
                UseShellExecute = true
            });

            RaiseEvent(new RoutedEventArgs(OpenFolderRequestedEvent, path));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"无法打开文件夹：{ex.Message}",
                "错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
