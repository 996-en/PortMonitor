using System.Diagnostics;
using System.Text;
using PortMonitor.Models;
using PortMonitor.Services;

internal static class DockerScanTests
{
    private const string Output = "web\t0.0.0.0:8080->80/tcp\napi\t[::]:8443->443/tcp, 127.0.0.1:5353->53/udp\nnone\t<none>\n";
    private static readonly string TestExe = Path.ChangeExtension(typeof(DockerScanTests).Assembly.Location, ".exe");

    public static void RunFakeDocker(string[] args)
    {
        var mode = args.Length > 1 ? args[1] : "";
        if (mode == "fail") { Environment.ExitCode = 1; return; }
        if (mode == "hang") { Thread.Sleep(Timeout.Infinite); return; }
        if (mode == "drain") WriteDrain(); else Console.Out.Write(Output);
    }

    private static void WriteDrain()
    {
        const int size = 256 * 1024;
        using var err = Console.OpenStandardError();
        err.Write(Enumerable.Repeat((byte)'e', size).ToArray());
        err.Flush();
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(Encoding.UTF8.GetBytes(new string('x', size) + "\n" + Output));
        stdout.Flush();
    }

    public static async Task RunAsync()
    {
        foreach (var test in new Func<Task>[] { NormalAsync, UnavailableAsync, DrainAsync, TimeoutAsync, CancellationAsync }) await test();
        Console.WriteLine("Docker scan tests passed.");
    }

    private static DockerPortScanner CreateScanner(string mode, List<string> calls, TimeSpan timeout,
        TaskCompletionSource<bool>? exited = null) =>
        new(info =>
        {
            calls.Add($"{info.FileName} {info.Arguments}");
            var psi = new ProcessStartInfo(TestExe)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            psi.ArgumentList.Add("--fake-docker");
            psi.ArgumentList.Add(mode);
            var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动模拟 docker");
            if (exited is not null)
            {
                process.EnableRaisingEvents = true; process.Exited += (_, _) => exited.TrySetResult(true);
                if (process.HasExited) exited.TrySetResult(true);
            }
            return process;
        }, timeout);

    private static TaskCompletionSource<bool> ExitSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task CheckExitedAsync(TaskCompletionSource<bool> exited)
    {
        try { await exited.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { throw new InvalidOperationException("超时或取消后模拟子进程未被清理"); }
    }

    private static void CheckSinglePs(List<string> calls) =>
        Check(calls.Count == 1 && calls[0].StartsWith("docker ps ", StringComparison.Ordinal),
            $"每次扫描应只启动一次 docker ps，实际：{string.Join(", ", calls)}");

    private static async Task NormalAsync()
    {
        var calls = new List<string>();
        var results = await CreateScanner("normal", calls, TimeSpan.FromSeconds(2)).ScanAsync();
        CheckSinglePs(calls);
        Check(results.Count == 3, $"正常输出应解析出 3 条映射，实际 {results.Count} 条");
        Check(results.Any(r => r is { Protocol: "TCP", LocalAddress: "0.0.0.0", LocalPort: 8080, RemotePort: 80, ProcessName: "docker (web)", SourceKind: PortSourceKind.DockerPublished }), "IPv4/tcp 映射解析错误");
        Check(results.Any(r => r is { Protocol: "UDP", LocalAddress: "127.0.0.1", LocalPort: 5353, RemotePort: 53 }), "udp 映射解析错误");
        Check(results.Any(r => r is { Protocol: "TCP", LocalAddress: "::", LocalPort: 8443, RemotePort: 443 }), "IPv6 通配映射解析错误");
    }

    private static async Task UnavailableAsync()
    {
        var calls = new List<string>();
        var results = await CreateScanner("fail", calls, TimeSpan.FromSeconds(2)).ScanAsync();
        Check(results.Count == 0, "Docker 不可用时应降级为空");
        CheckSinglePs(calls);
    }

    private static async Task DrainAsync()
    {
        var calls = new List<string>();
        var exited = ExitSignal();
        var results = await CreateScanner("drain", calls, TimeSpan.FromSeconds(2), exited).ScanAsync();
        CheckSinglePs(calls);
        Check(results.Count == 3, "双管道大输出未被并发排空或解析失败");
        await CheckExitedAsync(exited);
    }

    private static async Task TimeoutAsync()
    {
        var calls = new List<string>();
        var exited = ExitSignal();
        var results = await CreateScanner("hang", calls, TimeSpan.FromMilliseconds(200), exited).ScanAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Check(results.Count == 0, "超时应降级为空");
        CheckSinglePs(calls);
        await CheckExitedAsync(exited);
    }

    private static async Task CancellationAsync()
    {
        var calls = new List<string>();
        var exited = ExitSignal();
        using var cts = new CancellationTokenSource();
        var task = CreateScanner("hang", calls, TimeSpan.FromSeconds(5), exited).ScanAsync(cts.Token);
        cts.Cancel();
        try { await task.WaitAsync(TimeSpan.FromSeconds(2)); throw new InvalidOperationException("调用方取消必须向外传递"); }
        catch (OperationCanceledException) { }
        CheckSinglePs(calls);
        await CheckExitedAsync(exited);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
