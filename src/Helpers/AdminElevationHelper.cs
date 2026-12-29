using System.ComponentModel;
using System.Diagnostics;

namespace PortMonitor.Helpers;

internal enum ElevatedKillStatus
{
    Success,
    Failed,
    Cancelled
}

/// <summary>
/// 管理员权限提权辅助类。
/// </summary>
internal static class AdminElevationHelper
{
    /// <summary>
    /// 通过 UAC 提权执行 taskkill 强制结束指定进程及其子进程。
    /// </summary>
    internal static ElevatedKillStatus KillProcessesElevated(IReadOnlyCollection<int> processIds)
    {
        var pendingIds = processIds.Where(id => id > 0 && ProcessHelper.IsProcessRunning(id)).Distinct().ToList();
        if (pendingIds.Count == 0)
        {
            return ElevatedKillStatus.Success;
        }

        try
        {
            var arguments = string.Join(' ', pendingIds.Select(id => $"/PID {id}")) + " /F /T";
            var startInfo = new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = arguments,
                Verb = "runas",
                UseShellExecute = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var process = Process.Start(startInfo);
            process?.WaitForExit(15000);

            return pendingIds.All(id => !ProcessHelper.IsProcessRunning(id))
                ? ElevatedKillStatus.Success
                : ElevatedKillStatus.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1223)
        {
            return ElevatedKillStatus.Cancelled;
        }
        catch
        {
            return pendingIds.All(id => !ProcessHelper.IsProcessRunning(id))
                ? ElevatedKillStatus.Success
                : ElevatedKillStatus.Failed;
        }
    }
}

internal static class ProcessHelper
{
    internal static bool IsProcessRunning(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
