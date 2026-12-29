using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PortMonitor.Models;
using PortMonitor.ViewModels;

namespace PortMonitor.Views;

public partial class MainPageView : UserControl
{
    public MainPageView()
    {
        InitializeComponent();
    }

    private void OnPortsGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || DataContext is not MainViewModel viewModel
            || FindAncestor<CheckBox>(source) is not null
            || FindAncestor<DataGridColumnHeader>(source) is not null)
        {
            return;
        }

        var row = FindAncestor<DataGridRow>(source);
        if (row?.Item is not PortOccupancyInfo port)
        {
            return;
        }

        if (viewModel.DetailPort?.SelectionKey == port.SelectionKey)
        {
            viewModel.DetailPort = null;
            port.IsSelected = false;
            PortsGrid.UnselectAll();
            e.Handled = true;
            return;
        }

        viewModel.DetailPort = port;
        port.IsSelected = true;
        PortsGrid.SelectedItem = port;
    }

    private void OnOpenFolderRequested(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this)?.DataContext is MainViewModel vm)
        {
            vm.StatusMessage = "已在资源管理器中打开所在文件夹";
        }
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}
