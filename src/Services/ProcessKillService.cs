using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using PortMonitor.Helpers;
using PortMonitor.Models;
using Serilog;

namespace PortMonitor.Services;

/// <summary>
/// 结束占用端口的进程，普通权限失败时按需 UAC 提权。
/// </summary>
public sealed class ProcessKillService : IProcessKillService
{
    public Task<KillBatchResult> KillBatchAsync(
        IReadOnlyList<PortOccupancyInfo> targets,
        CancellationToken cancellationToken = default)
    {
        if (Application.Current?.Dispatcher.CheckAccess() == false)
        {
            return Application.Current.Dispatcher.InvokeAsync(
                () => KillBatchInternal(targets, cancellationToken)).Task;
        }

        return Task.FromResult(KillBatchInternal(targets, cancellationToken));
    }

    public async Task<KillProcessResult> KillAsync(
        PortOccupancyInfo target,
        bool confirm = true,
        CancellationToken cancellationToken = default)
    {
        if (target.IsDockerMapping || !target.CanKillProcess)
        {
            if (confirm)
            {
                MessageBox.Show(
                    "Docker 映射端口无法直接结束进程，请在 Docker Desktop 中停止对应容器。",
                    "无法结束",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            return KillProcessResult.Cancelled;
        }

        if (confirm)
        {
            var confirmed = MessageBox.Show(
                $"确定要结束以下进程吗？\n\n进程：{target.ProcessName}\n进程 ID：{target.ProcessId}\n端口：{target.LocalAddress}:{target.LocalPort}\n协议：{target.Protocol}",
                "确认结束进程",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmed != MessageBoxResult.Yes)
            {
                Log.Information("用户取消结束进程，进程 ID={Pid}，进程={ProcessName}，端口={Port}",
                    target.ProcessId, target.ProcessName, target.LocalPort);
                return KillProcessResult.Cancelled;
            }
        }

        var batch = await KillBatchAsync([target], cancellationToken).ConfigureAwait(false);
        return batch.Cancelled
            ? KillProcessResult.Cancelled
            : batch.SuccessCount > 0
                ? KillProcessResult.Success
                : KillProcessResult.Failed;
    }

    private static KillBatchResult KillBatchInternal(
        IReadOnlyList<PortOccupancyInfo> targets,
        CancellationToken cancellationToken)
    {
        var uniqueTargets = targets
            .Where(t => t.CanKillProcess && !t.IsDockerMapping)
            .GroupBy(t => t.ProcessId)
            .Select(g => g.First())
            .ToList();

        if (uniqueTargets.Count == 0)
        {
            return new KillBatchResult(0, 0, false);
        }

        var successCount = 0;
        var needsElevation = new List<PortOccupancyInfo>();

        foreach (var target in uniqueTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!ProcessHelper.IsProcessRunning(target.ProcessId))
            {
                successCount++;
                continue;
            }

            switch (TryKillDirect(target, cancellationToken))
            {
                case KillProcessResult.Success:
                    successCount++;
                    break;
                case KillProcessResult.AccessDeniedNeedsElevation:
                    needsElevation.Add(target);
                    break;
            }
        }

        if (needsElevation.Count == 0)
        {
            return new KillBatchResult(successCount, 0, false);
        }

        var confirm = MessageBox.Show(
            needsElevation.Count == 1
                ? "当前权限不足，需要管理员权限才能结束该进程。\n是否继续并弹出 UAC 提权？"
                : $"当前权限不足，需要管理员权限才能结束 {needsElevation.Count} 个进程。\n是否继续并弹出 UAC 提权？",
            "需要管理员权限",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            Log.Information("用户取消 UAC 提权结束进程");
            return new KillBatchResult(successCount, needsElevation.Count, true);
        }

        var processIds = needsElevation.Select(t => t.ProcessId).ToList();
        Log.Information("尝试提权结束进程，进程 ID={ProcessIds}", string.Join(", ", processIds));

        var elevationStatus = AdminElevationHelper.KillProcessesElevated(processIds);
        if (elevationStatus == ElevatedKillStatus.Cancelled)
        {
            Log.Information("用户取消 UAC 提权");
            return new KillBatchResult(successCount, needsElevation.Count, true);
        }

        var elevatedSuccessCount = processIds.Count(id => !ProcessHelper.IsProcessRunning(id));
        successCount += elevatedSuccessCount;

        var failedCount = needsElevation.Count - elevatedSuccessCount;
        if (failedCount > 0)
        {
            Log.Error("提权后仍有 {Count} 个进程未能结束，进程 ID={ProcessIds}",
                failedCount,
                string.Join(", ", processIds.Where(ProcessHelper.IsProcessRunning)));
            MessageBox.Show(
                failedCount == 1
                    ? "提权后仍无法结束该进程。"
                    : $"提权后仍有 {failedCount} 个进程无法结束。",
                "操作失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        else
        {
            Log.Information("通过提权成功结束 {Count} 个进程", elevatedSuccessCount);
        }

        return new KillBatchResult(successCount, failedCount, false);
    }

    private static KillProcessResult TryKillDirect(
        PortOccupancyInfo target,
        CancellationToken cancellationToken)
    {
        Log.Information("尝试结束进程，进程 ID={Pid}，进程={ProcessName}，端口={Port}，协议={Protocol}",
            target.ProcessId, target.ProcessName, target.LocalPort, target.Protocol);

        try
        {
            if (!TryValidateProcess(target))
            {
                if (!ProcessHelper.IsProcessRunning(target.ProcessId))
                {
                    return KillProcessResult.Success;
                }

                Log.Warning("结束进程前校验失败，进程 ID={Pid} 与进程名 {ProcessName} 不匹配",
                    target.ProcessId, target.ProcessName);
                return KillProcessResult.Failed;
            }

            using var process = Process.GetProcessById(target.ProcessId);
            process.Kill(entireProcessTree: true);
            process.WaitForExit((int)TimeSpan.FromSeconds(5).TotalMilliseconds);

            Log.Information("成功结束进程，进程 ID={Pid}，进程={ProcessName}", target.ProcessId, target.ProcessName);
            return KillProcessResult.Success;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5)
        {
            Log.Warning(ex, "结束进程需要管理员权限，进程 ID={Pid}", target.ProcessId);
            return KillProcessResult.AccessDeniedNeedsElevation;
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Warning(ex, "结束进程需要管理员权限，进程 ID={Pid}", target.ProcessId);
            return KillProcessResult.AccessDeniedNeedsElevation;
        }
        catch (ArgumentException)
        {
            return KillProcessResult.Success;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "结束进程失败，进程 ID={Pid}", target.ProcessId);
            return KillProcessResult.Failed;
        }
    }

    /// <summary>
    /// 结束进程前二次校验 PID 与进程名是否仍匹配，避免 PID 复用误杀。
    /// </summary>
    private static bool TryValidateProcess(PortOccupancyInfo target)
    {
        if (target.ProcessId <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(target.ProcessId);
            return string.Equals(process.ProcessName, target.ProcessName, StringComparison.OrdinalIgnoreCase)
                   || target.ProcessName is "(无法访问)" or "(系统)"
                   || target.ProcessName.StartsWith(process.ProcessName, StringComparison.OrdinalIgnoreCase)
                   || process.ProcessName.StartsWith(target.ProcessName.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }
}
