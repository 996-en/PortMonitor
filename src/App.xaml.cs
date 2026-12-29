using System.Windows;
using PortMonitor.Services;

namespace PortMonitor;

/// <summary>
/// 应用程序入口，负责日志初始化与退出清理。
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);
        var args = e.Args;
        if (ElevatedNetshHelper.IsHelperInvocation(args))
        {
            _ = RunElevatedHelperAsync(args);
            return;
        }

        LoggingService.Initialize();
        AppServices.Initialize();
        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    private async Task RunElevatedHelperAsync(IReadOnlyList<string> args)
    {
        try
        {
            Environment.ExitCode = ElevatedNetshHelper.IsWinNatHelperInvocation(args)
                ? await ElevatedNetshHelper.RunWinNatHelperInvocationAsync(args)
                : await ElevatedNetshHelper.RunHelperInvocationAsync(args);
        }
        catch
        {
            Environment.ExitCode = 1;
        }
        finally
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        LoggingService.Shutdown();
        base.OnExit(e);
    }
}
