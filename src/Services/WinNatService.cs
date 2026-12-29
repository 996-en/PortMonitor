using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortMonitor.Models;

namespace PortMonitor.Services;

public enum WinNatServiceState { Running, Stopped, Unknown }
public enum WinNatOperationStatus { Succeeded, Failed, TimedOut, UacCancelled }

public sealed record WinNatStatusResult(WinNatServiceState State, string? Error = null);
public sealed record WinNatOperationResult(WinNatOperationStatus Status, string? Error = null);

public sealed record WinNatPauseState(int Port, string Protocol, string IpFamily, DateTimeOffset PausedAt);

public interface IWinNatService
{
    Task<WinNatStatusResult> QueryStatusAsync(CancellationToken cancellationToken = default);
    Task<WinNatOperationResult> StopAsync(CancellationToken cancellationToken = default);
    Task<WinNatOperationResult> StartAsync(CancellationToken cancellationToken = default);
    WinNatPauseState? LoadPauseState();
    void SavePauseState(WinNatPauseState state);
    void ClearPauseState();
}

/// <summary>执行用户原来使用的 net stop/start winnat 流程，命令和服务名固定。</summary>
public sealed class WinNatService : IWinNatService
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly string SystemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly Regex ServiceStateLine = new(
        @"STATE\s*:\s*(?<code>\d+)\s+(?<name>[A-Z]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string StatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PortMonitor", "winnat-pause.json");

    public async Task<WinNatStatusResult> QueryStatusAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunScAsync(cancellationToken);
        if (result.ExitCode != 0)
            return new(WinNatServiceState.Unknown, result.Error ?? result.Output);
        var stateMatch = ServiceStateLine.Match(result.Output);
        if (!stateMatch.Success)
            return new(WinNatServiceState.Unknown, "sc.exe 未返回可识别的 WinNAT 状态。");
        if (stateMatch.Groups["code"].Value == "4"
            && stateMatch.Groups["name"].Value.Equals("RUNNING", StringComparison.OrdinalIgnoreCase))
            return new(WinNatServiceState.Running);
        if (stateMatch.Groups["code"].Value == "1"
            && stateMatch.Groups["name"].Value.Equals("STOPPED", StringComparison.OrdinalIgnoreCase))
            return new(WinNatServiceState.Stopped);
        return new(WinNatServiceState.Unknown, "sc.exe 未返回可识别的 WinNAT 状态。");
    }

    public Task<WinNatOperationResult> StopAsync(CancellationToken cancellationToken = default) =>
        RunChangeAsync("stop", cancellationToken);

    public Task<WinNatOperationResult> StartAsync(CancellationToken cancellationToken = default) =>
        RunChangeAsync("start", cancellationToken);

    public WinNatPauseState? LoadPauseState()
    {
        try
        {
            if (!File.Exists(StatePath)) return null;
            return JsonSerializer.Deserialize<WinNatPauseState>(File.ReadAllText(StatePath));
        }
        catch { return null; }
    }

    public void SavePauseState(WinNatPauseState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, StatePath, true);
    }

    public void ClearPauseState()
    {
        try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { }
    }

    private static async Task<WinNatOperationResult> RunChangeAsync(string action, CancellationToken cancellationToken)
    {
        if (action is not ("stop" or "start"))
            return new(WinNatOperationStatus.Failed, "不允许的 WinNAT 操作。");
        try
        {
            var result = IsElevated()
                ? await RunNetAsync(action, cancellationToken)
                : ToData(await ElevatedNetshHelper.RunWinNatAsync(action, cancellationToken));
            if (result.ExitCode == -1)
                return new(WinNatOperationStatus.TimedOut, result.Error);
            if (result.ExitCode != 0)
                return new(WinNatOperationStatus.Failed, FormatError(action, result));
            return new(WinNatOperationStatus.Succeeded);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(WinNatOperationStatus.UacCancelled, "用户取消了管理员权限请求。");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(WinNatOperationStatus.Failed, ex.Message);
        }
    }

    private static async Task<WinNatOperationResultData> RunScAsync(CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(Path.Combine(SystemDirectory, "sc.exe"), "query winnat")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        }};
        process.Start();
        var outputTask = ReadCommandOutputAsync(process.StandardOutput.BaseStream);
        var errorTask = ReadCommandOutputAsync(process.StandardError.BaseStream);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            return new(process.ExitCode, (await outputTask) + Environment.NewLine + await errorTask, null);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            return new(-1, string.Empty, "sc.exe 查询 WinNAT 状态超时");
        }
    }

    private static async Task<WinNatOperationResultData> RunNetAsync(string action, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(Path.Combine(SystemDirectory, "net.exe"), $"{action} winnat")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        }};
        process.Start();
        var outputTask = ReadCommandOutputAsync(process.StandardOutput.BaseStream);
        var errorTask = ReadCommandOutputAsync(process.StandardError.BaseStream);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            return new(process.ExitCode, await outputTask, await errorTask);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            return new(-1, string.Empty, "net.exe 操作 WinNAT 超时");
        }
    }

    private static string FormatError(string action, WinNatOperationResultData result) =>
        $"net {action} winnat 失败（退出码 {result.ExitCode}）：{result.Error ?? result.Output}";

    private static bool IsElevated() => new WindowsPrincipal(WindowsIdentity.GetCurrent())
        .IsInRole(WindowsBuiltInRole.Administrator);

    private static WinNatOperationResultData ToData(ElevatedNetshHelper.HelperResult result) =>
        new(result.ExitCode, result.Output, result.Error);

    private static async Task<string> ReadCommandOutputAsync(Stream stream)
    {
        await using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return NetshOutputDecoder.Decode(buffer.ToArray());
    }

    private sealed record WinNatOperationResultData(int ExitCode, string Output, string? Error);
}

/// <summary>目标端口必须是搜索框中的单个数字，并且由所点范围覆盖。</summary>
public static class WinNatReleaseRules
{
    public static bool TryGetTargetPort(string? searchText, ExcludedPortRangeInfo range, out int port)
    {
        port = 0;
        return int.TryParse(searchText?.Trim(), out port)
            && port is >= 1 and <= 65535 && range.Contains(port);
    }
}
