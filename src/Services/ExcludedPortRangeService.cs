using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.RegularExpressions;
using PortMonitor.Models;

namespace PortMonitor.Services;

/// <summary>读取和精确删除 Windows active excludedportrange。</summary>
public sealed class ExcludedPortRangeService : IExcludedPortRangeService
{
    private static readonly Regex RangeLine = new(
        @"^\s*(?<start>\d{1,5})\s+(?<end>\d{1,5})(?:\s+(?<admin>\*))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly string NetshPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");

    public Task<ExcludedPortRangeReadResult> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(RunReadQueryAsync, cancellationToken);

    private static async Task<CommandResult> RunReadQueryAsync(string arguments, CancellationToken cancellationToken)
    {
        using var process = CreateNetshProcess(arguments, useShellExecute: false);
        return await RunProcessAsync(process, cancellationToken, cleanupOnCancellation: true);
    }

    private static Process CreateNetshProcess(string arguments, bool useShellExecute) => new()
    {
        StartInfo = new ProcessStartInfo(NetshPath, arguments)
        {
            UseShellExecute = useShellExecute, Verb = useShellExecute ? "runas" : string.Empty,
            CreateNoWindow = !useShellExecute, RedirectStandardOutput = !useShellExecute,
            RedirectStandardError = !useShellExecute, WindowStyle = ProcessWindowStyle.Hidden
        }
    };

    internal async Task<ExcludedPortRangeReadResult> ReadAsync(
        Func<string, CancellationToken, Task<CommandResult>> query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var queries = new (string IpFamily, string Protocol)[]
        {
            ("ipv4", "tcp"),
            ("ipv4", "udp"),
            ("ipv6", "tcp"),
            ("ipv6", "udp"),
        };
        var results = await Task.WhenAll(queries.Select(item =>
            RunQueryAsync(query, item.IpFamily, item.Protocol, cancellationToken)));
        cancellationToken.ThrowIfCancellationRequested();

        var ranges = new List<ExcludedPortRangeInfo>();
        for (var index = 0; index < results.Length; index++)
        {
            var (ipFamily, protocol) = queries[index];
            var result = results[index];
            if (result.Status != ExcludedPortRangeReadStatus.Success)
            {
                return new(result.Status, [], result.Error);
            }

            if (result.ExitCode != 0)
            {
                return new(ExcludedPortRangeReadStatus.Failed, [],
                    $"netsh 查询失败（退出码 {result.ExitCode}）：{result.Error ?? result.Output}");
            }

            ranges.AddRange(ParseRanges(result.Output, protocol.ToUpperInvariant(), ipFamily));
        }

        return new(ExcludedPortRangeReadStatus.Success, ranges);
    }

    private static async Task<CommandResult> RunQueryAsync(
        Func<string, CancellationToken, Task<CommandResult>> query,
        string ipFamily, string protocol, CancellationToken cancellationToken)
    {
        try
        {
            return await query(
                $"interface {ipFamily} show excludedportrange protocol={protocol} store=active",
                cancellationToken);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new(ExcludedPortRangeReadStatus.Failed, -1, string.Empty, ex.Message);
        }
    }

    public async Task<ExcludedPortRangeRemoveResult> RemoveAsync(
        ExcludedPortRangeInfo range, CancellationToken cancellationToken = default)
    {
        if (range.StartPort is < 1 or > 65535 || range.NumberOfPorts is < 1
            || range.NumberOfPorts > 65536 - range.StartPort
            || range.Protocol is not ("TCP" or "UDP")
            || range.IpFamily is not ("ipv4" or "ipv6"))
        {
            return new(ExcludedPortRangeRemoveStatus.Failed, "目标范围参数无效");
        }

        var read = await ReadAsync(cancellationToken);
        if (read.Status == ExcludedPortRangeReadStatus.TimedOut)
            return new(ExcludedPortRangeRemoveStatus.TimedOut, read.Error);
        if (read.Status != ExcludedPortRangeReadStatus.Success)
            return new(ExcludedPortRangeRemoveStatus.Failed, read.Error);
        if (!read.Ranges.Any(r => SameRange(r, range)))
            return new(ExcludedPortRangeRemoveStatus.NotFound, "操作前重新读取时目标范围已不存在");

        try
        {
            CommandResult result;
            if (IsElevated())
            {
                result = await RunNetshAsync(
                    BuildDeleteCommand(range), useShellExecute: false, cancellationToken);
            }
            else
            {
                var elevated = await ElevatedNetshHelper.RunElevatedAsync(
                    range.IpFamily, range.Protocol, range.StartPort, range.NumberOfPorts,
                    cancellationToken);
                result = new(elevated.ExitCode == -1
                        ? ExcludedPortRangeReadStatus.TimedOut
                        : ExcludedPortRangeReadStatus.Success,
                    elevated.ExitCode,
                    elevated.Output, elevated.Error);
            }
            if (result.Status == ExcludedPortRangeReadStatus.TimedOut)
                return new(ExcludedPortRangeRemoveStatus.TimedOut, result.Error);
            if (result.ExitCode != 0)
                return new(ExcludedPortRangeRemoveStatus.Failed,
                    $"目标 {range.IpFamily}/{range.Protocol} {range.DisplayRange}："
                    + FormatCommandError(result.ExitCode, result.Error, result.Output));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(ExcludedPortRangeRemoveStatus.UacCancelled, "用户取消了管理员权限请求");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new(ExcludedPortRangeRemoveStatus.Failed, ex.Message);
        }

        var after = await ReadAsync(cancellationToken);
        if (after.Status == ExcludedPortRangeReadStatus.TimedOut)
            return new(ExcludedPortRangeRemoveStatus.TimedOut, after.Error);
        if (after.Status != ExcludedPortRangeReadStatus.Success)
            return new(ExcludedPortRangeRemoveStatus.Failed, after.Error);
        return after.Ranges.Any(r => SameRange(r, range))
            ? new(ExcludedPortRangeRemoveStatus.Failed, "命令完成后目标范围仍存在")
            : new(ExcludedPortRangeRemoveStatus.Removed);
    }

    private static string BuildDeleteCommand(ExcludedPortRangeInfo range) =>
        $"interface {range.IpFamily} delete excludedportrange protocol={range.Protocol.ToLowerInvariant()} "
        + $"startport={range.StartPort} numberofports={range.NumberOfPorts} store=active";

    private static string FormatCommandError(int exitCode, string? error, string? output)
    {
        var details = string.Join(Environment.NewLine,
            new[] { error, output }.Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text!.Trim()));
        return string.IsNullOrWhiteSpace(details)
            ? $"netsh 解除失败（退出码 {exitCode}）：Windows 未返回错误文本"
            : $"netsh 解除失败（退出码 {exitCode}）：{details}"
              + (IsAccessDenied(details)
                  ? " Windows 拒绝直接删除此排除范围；它可能仍由系统网络组件动态管理。程序不会自动停止服务或修改其他系统配置。"
                  : string.Empty);
    }

    private static bool IsAccessDenied(string details) =>
        details.Contains("拒绝访问", StringComparison.OrdinalIgnoreCase)
        || details.Contains("access is denied", StringComparison.OrdinalIgnoreCase);

    private static bool IsElevated() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);

    public static IReadOnlyList<ExcludedPortRangeInfo> ParseRanges(string output, string protocol, string ipFamily)
    {
        var ranges = new List<ExcludedPortRangeInfo>();
        foreach (var line in output.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var match = RangeLine.Match(line);
            if (!match.Success
                || !int.TryParse(match.Groups["start"].Value, out var start)
                || !int.TryParse(match.Groups["end"].Value, out var end)
                || start is < 1 or > 65535 || end < start || end > 65535)
                continue;
            ranges.Add(new ExcludedPortRangeInfo
            {
                Protocol = protocol, IpFamily = ipFamily,
                StartPort = start, NumberOfPorts = end - start + 1,
                IsAdministratorExcluded = match.Groups["admin"].Success
            });
        }
        return ranges;
    }

    private static bool SameRange(ExcludedPortRangeInfo left, ExcludedPortRangeInfo right) =>
        left.Protocol == right.Protocol && left.IpFamily == right.IpFamily
        && left.StartPort == right.StartPort && left.NumberOfPorts == right.NumberOfPorts;

    private static async Task<CommandResult> RunNetshAsync(
        string arguments, bool useShellExecute, CancellationToken cancellationToken)
    {
        using var process = CreateNetshProcess(arguments, useShellExecute);
        return await RunProcessAsync(process, cancellationToken);
    }

    internal static async Task<CommandResult> RunProcessAsync(
        Process process, CancellationToken cancellationToken, bool cleanupOnCancellation = false)
    {
        process.Start();
        var outputTask = process.StartInfo.RedirectStandardOutput
            ? ReadNetshOutputAsync(process.StandardOutput.BaseStream)
            : Task.FromResult(string.Empty);
        var errorTask = process.StartInfo.RedirectStandardError
            ? ReadNetshOutputAsync(process.StandardError.BaseStream)
            : Task.FromResult(string.Empty);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            var output = await outputTask;
            var error = await errorTask;
            return new(ExcludedPortRangeReadStatus.Success,
                process.ExitCode, output, string.IsNullOrWhiteSpace(error) ? null : error.Trim());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested || cleanupOnCancellation)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            if (cancellationToken.IsCancellationRequested)
                throw;
            return new(ExcludedPortRangeReadStatus.TimedOut, -1, string.Empty, "netsh 操作超时");
        }
    }

    private static async Task<string> ReadNetshOutputAsync(Stream stream)
    {
        await using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return NetshOutputDecoder.Decode(buffer.ToArray());
    }

    internal sealed record CommandResult(ExcludedPortRangeReadStatus Status, int ExitCode, string Output, string? Error = null);
}
