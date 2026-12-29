using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace PortMonitor.Services;

/// <summary>在 UAC 提权进程中执行受限的 netsh 删除命令，并把原始输出传回主进程。</summary>
internal static class ElevatedNetshHelper
{
    private const string ArgumentName = "--netsh-delete-helper";
    private const string WinNatArgumentName = "--winnat-helper";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static bool IsHelperInvocation(IReadOnlyList<string> args) =>
        args.Count > 0 && (string.Equals(args[0], ArgumentName, StringComparison.Ordinal)
            || string.Equals(args[0], WinNatArgumentName, StringComparison.Ordinal));

    public static bool IsWinNatHelperInvocation(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], WinNatArgumentName, StringComparison.Ordinal);

    public static async Task<HelperResult> RunWinNatAsync(string action, CancellationToken cancellationToken)
    {
        if (action is not ("stop" or "start"))
            throw new ArgumentOutOfRangeException(nameof(action));

        var pipeName = $"PortMonitor-winnat-{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位当前程序路径，无法请求管理员权限。");
        var arguments = string.Join(' ', WinNatArgumentName, Quote(pipeName), action);
        using var elevatedProcess = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory,
        }) ?? throw new InvalidOperationException("无法启动管理员 WinNAT 辅助进程。");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Timeout);
        try
        {
            var connectionTask = server.WaitForConnectionAsync(timeoutCts.Token);
            var processExitTask = elevatedProcess.WaitForExitAsync();
            if (await Task.WhenAny(connectionTask, processExitTask) == processExitTask
                && !connectionTask.IsCompleted && !server.IsConnected)
            {
                return new(elevatedProcess.ExitCode, string.Empty,
                    $"管理员 WinNAT 辅助进程提前退出（退出码 {elevatedProcess.ExitCode}）");
            }
            await connectionTask;
            return await JsonSerializer.DeserializeAsync<HelperResult>(server,
                       cancellationToken: timeoutCts.Token)
                   ?? new(-1, string.Empty, "管理员 WinNAT 辅助进程未返回结果");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(-1, string.Empty, "WinNAT 操作超时，未收到管理员进程的结果");
        }
    }

    public static async Task<HelperResult> RunElevatedAsync(
        string family, string protocol, int startPort, int numberOfPorts,
        CancellationToken cancellationToken)
    {
        var pipeName = $"PortMonitor-netsh-{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
            throw new InvalidOperationException("无法定位当前程序路径，无法请求管理员权限。");

        var arguments = string.Join(' ',
            ArgumentName, Quote(pipeName), family, protocol, startPort, numberOfPorts);
        using var elevatedProcess = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = AppContext.BaseDirectory,
        }) ?? throw new InvalidOperationException("无法启动管理员辅助进程。");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Timeout);
        try
        {
            // 同时等待管道和辅助进程，避免参数异常等情况白等完整 30 秒。
            var connectionTask = server.WaitForConnectionAsync(timeoutCts.Token);
            var processExitTask = elevatedProcess.WaitForExitAsync();
            if (await Task.WhenAny(connectionTask, processExitTask) == processExitTask
                && !connectionTask.IsCompleted && !server.IsConnected)
            {
                return new(elevatedProcess.ExitCode, string.Empty,
                    $"管理员辅助进程提前退出（退出码 {elevatedProcess.ExitCode}）");
            }

            await connectionTask;
            var result = await JsonSerializer.DeserializeAsync<HelperResult>(
                server, cancellationToken: timeoutCts.Token);
            return result ?? new(-1, string.Empty, "管理员辅助进程未返回结果");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(-1, string.Empty, "netsh 操作超时，未收到管理员进程的结果");
        }
    }

    /// <summary>提权子进程入口。参数只接受固定协议、地址族和数字范围。</summary>
    public static async Task<int> RunHelperInvocationAsync(IReadOnlyList<string> args)
    {
        if (args.Count != 6 || !TryParseArguments(args, out var pipeName, out var family,
                out var protocol, out var startPort, out var numberOfPorts))
            return 87;

        var command = $"interface {family} delete excludedportrange protocol={protocol} "
            + $"startport={startPort} numberofports={numberOfPorts} store=active";
        var result = await RunNetshAsync(command);
        try
        {
            await using var client = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            using var timeoutCts = new CancellationTokenSource(Timeout);
            await client.ConnectAsync(timeoutCts.Token);
            await JsonSerializer.SerializeAsync(client, result, cancellationToken: timeoutCts.Token);
            await client.FlushAsync(timeoutCts.Token);
        }
        catch
        {
            return 1;
        }

        return result.ExitCode;
    }

    public static async Task<int> RunWinNatHelperInvocationAsync(IReadOnlyList<string> args)
    {
        if (args.Count != 3 || !IsWinNatPipeName(args[1]) || args[2] is not ("stop" or "start"))
            return 87;

        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "net.exe");
        var result = await RunCommandAsync(executable, $"{args[2]} winnat");
        try
        {
            await using var client = new NamedPipeClientStream(".", args[1], PipeDirection.Out, PipeOptions.Asynchronous);
            using var timeoutCts = new CancellationTokenSource(Timeout);
            await client.ConnectAsync(timeoutCts.Token);
            await JsonSerializer.SerializeAsync(client, result, cancellationToken: timeoutCts.Token);
            await client.FlushAsync(timeoutCts.Token);
        }
        catch { return 1; }
        return result.ExitCode;
    }

    private static bool TryParseArguments(IReadOnlyList<string> args, out string pipeName,
        out string family, out string protocol, out int startPort, out int numberOfPorts)
    {
        pipeName = args[1];
        family = args[2].ToLowerInvariant();
        protocol = args[3].ToLowerInvariant();
        startPort = 0;
        numberOfPorts = 0;
        return IsPipeName(pipeName)
            && family is "ipv4" or "ipv6"
            && protocol is "tcp" or "udp"
            && int.TryParse(args[4], out startPort)
            && int.TryParse(args[5], out numberOfPorts)
            && startPort is >= 1 and <= 65535
            && numberOfPorts is >= 1
            && numberOfPorts <= 65536 - startPort;
    }

    private static bool IsPipeName(string value) =>
        value.StartsWith("PortMonitor-netsh-", StringComparison.Ordinal)
        && value.Length == "PortMonitor-netsh-".Length + 32
        && value["PortMonitor-netsh-".Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool IsWinNatPipeName(string value) =>
        value.StartsWith("PortMonitor-winnat-", StringComparison.Ordinal)
        && value.Length == "PortMonitor-winnat-".Length + 32
        && value["PortMonitor-winnat-".Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private static async Task<HelperResult> RunNetshAsync(string arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        }};
        process.Start();
        var outputTask = ReadNetshOutputAsync(process.StandardOutput.BaseStream);
        var errorTask = ReadNetshOutputAsync(process.StandardError.BaseStream);
        using var timeoutCts = new CancellationTokenSource(Timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            return new(process.ExitCode, await outputTask, await errorTask);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            return new(-1, string.Empty, "netsh 操作超时");
        }
    }

    private static async Task<HelperResult> RunCommandAsync(string executable, string arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        }};
        process.Start();
        var outputTask = ReadNetshOutputAsync(process.StandardOutput.BaseStream);
        var errorTask = ReadNetshOutputAsync(process.StandardError.BaseStream);
        using var timeoutCts = new CancellationTokenSource(Timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            return new(process.ExitCode, await outputTask, await errorTask);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            return new(-1, string.Empty, "WinNAT 操作超时");
        }
    }

    private static async Task<string> ReadNetshOutputAsync(Stream stream)
    {
        await using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return NetshOutputDecoder.Decode(buffer.ToArray());
    }

    public sealed record HelperResult(int ExitCode, string Output, string? Error);
}
