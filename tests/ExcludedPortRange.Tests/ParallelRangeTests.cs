using System.ComponentModel;
using System.Diagnostics;
using PortMonitor.Services;
using CommandResult = PortMonitor.Services.ExcludedPortRangeService.CommandResult;

/// <summary>四次只读查询的确定性并发测试：只注入模拟查询或隔离测试子进程，不执行真实 netsh。</summary>
internal static class ParallelRangeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly (string IpFamily, string Protocol, int StartPort)[] Expected =
        [("ipv4", "TCP", 1000), ("ipv4", "UDP", 2000), ("ipv6", "TCP", 3000), ("ipv6", "UDP", 4000)];

    public static async Task RunAsync()
    {
        await OrderAndParallelismAsync();
        await FailuresNoPartialAsync();
        await ChildProcessCancellationAsync();
        Console.WriteLine("Parallel range tests passed.");
    }

    private static async Task OrderAndParallelismAsync()
    {
        var service = new ExcludedPortRangeService();
        var calls = new TaskCompletionSource<CommandResult>[4];
        var started = 0;
        Task<CommandResult> Query(string arguments, CancellationToken _)
        {
            var index = IndexOf(arguments);
            calls[index] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref started);
            return calls[index].Task;
        }
        var readTask = service.ReadAsync(Query, CancellationToken.None);
        Check(!readTask.IsCompleted, "四个查询未完成时 ReadAsync 不应提前完成");
        Check(started == 4, "ReadAsync 返回前应已启动四个查询");
        for (var index = 3; index >= 0; index--)
        {
            var port = Expected[index].StartPort;
            calls[index].SetResult(new CommandResult(ExcludedPortRangeReadStatus.Success, 0, $"{port} {port}"));
        }
        var result = await readTask.WaitAsync(Timeout);
        Check(result.Status == ExcludedPortRangeReadStatus.Success, "四个查询全部成功应返回成功");
        var actual = result.Ranges.Select(r => (r.IpFamily, r.Protocol, r.StartPort)).ToArray();
        Check(actual.SequenceEqual(Expected), "返回顺序必须保持 ipv4/TCP、ipv4/UDP、ipv6/TCP、ipv6/UDP");
    }

    private static async Task FailuresNoPartialAsync()
    {
        var service = new ExcludedPortRangeService();
        var cases = new (string Name, Func<CommandResult> Bad, ExcludedPortRangeReadStatus Status, string Error)[]
        {
            ("非零退出", () => new CommandResult(ExcludedPortRangeReadStatus.Success, 3, "部分输出", "模拟失败"),
                ExcludedPortRangeReadStatus.Failed, "3"),
            ("超时", () => new CommandResult(ExcludedPortRangeReadStatus.TimedOut, -1, "", "模拟超时"),
                ExcludedPortRangeReadStatus.TimedOut, "模拟超时"),
            ("异常", () => throw new Win32Exception("模拟异常"),
                ExcludedPortRangeReadStatus.Failed, "模拟异常"),
        };
        foreach (var item in cases)
        {
            Task<CommandResult> Query(string arguments, CancellationToken _) =>
                Task.FromResult(IndexOf(arguments) == 1 ? item.Bad() : SuccessFor(arguments));
            var result = await service.ReadAsync(Query, CancellationToken.None).WaitAsync(Timeout);
            Check(result.Status == item.Status && result.Ranges.Count == 0, $"{item.Name}时不得返回部分数据");
            Check(result.Error is not null && result.Error.Contains(item.Error), $"{item.Name}错误信息不正确");
        }
    }

    private static async Task ChildProcessCancellationAsync()
    {
        var powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe");
        var processes = Enumerable.Range(0, 4).Select(_ => new Process
        {
            StartInfo = new ProcessStartInfo(
                powershell, "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 12\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            },
        }).ToArray();
        using var cts = new CancellationTokenSource();
        Task<ExcludedPortRangeReadResult>? readTask = null;
        try
        {
            var service = new ExcludedPortRangeService();
            readTask = service.ReadAsync(
                (arguments, token) => ExcludedPortRangeService.RunProcessAsync(
                    processes[IndexOf(arguments)], token, cleanupOnCancellation: true),
                cts.Token);
            Check(processes.All(process => !process.HasExited), "四个测试子进程未全部启动");
            cts.Cancel();
            try
            {
                await readTask.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("取消后读取不应返回结果");
            }
            catch (OperationCanceledException)
            {
            }
            foreach (var process in processes)
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Check(processes.All(process => process.HasExited), "取消后测试子进程未全部退出");
        }
        finally
        {
            cts.Cancel();
            if (readTask is not null)
                try { await readTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            foreach (var process in processes)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(true);
                    process.WaitForExit(2000);
                }
                catch { }
                process.Dispose();
            }
        }
    }

    private static int IndexOf(string arguments)
    {
        var family = arguments.Contains("ipv6", StringComparison.Ordinal) ? 2 : 0;
        return family + (arguments.Contains("protocol=tcp", StringComparison.Ordinal) ? 0 : 1);
    }

    private static CommandResult SuccessFor(string arguments)
    {
        var port = Expected[IndexOf(arguments)].StartPort;
        return new(ExcludedPortRangeReadStatus.Success, 0, $"{port} {port}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
