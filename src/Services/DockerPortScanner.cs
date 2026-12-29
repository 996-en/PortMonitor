using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PortMonitor.Services;

/// <summary>
/// 通过 docker ps 解析容器端口映射。
/// </summary>
public sealed partial class DockerPortScanner
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(1);
    private readonly Func<ProcessStartInfo, Process?> _startProcess;
    private readonly TimeSpan _timeout;

    [GeneratedRegex(@"((?:[\d\.]+|(?:\[::\])):(\d+))->(\d+)/(tcp|udp)", RegexOptions.IgnoreCase)]
    private static partial Regex PortMappingRegex();

    public DockerPortScanner() : this(Process.Start, DefaultTimeout)
    {
    }

    internal DockerPortScanner(Func<ProcessStartInfo, Process?> startProcess, TimeSpan timeout)
    {
        _startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        _timeout = timeout;
    }

    public IReadOnlyList<PortMonitor.Models.PortOccupancyInfo> Scan() =>
        ScanAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<IReadOnlyList<PortMonitor.Models.PortOccupancyInfo>> ScanAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Process? process;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "docker",
                Arguments = "ps --format \"{{.Names}}\t{{.Ports}}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            process = _startProcess(startInfo);
        }
        catch
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }

        if (process is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }

        using (process)
        {
            Task<string> outputTask;
            Task<string> errorTask;
            try
            {
                outputTask = process.StandardOutput.ReadToEndAsync();
                errorTask = process.StandardError.ReadToEndAsync();
            }
            catch
            {
                await CleanupAsync(process, null, null).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return [];
            }

            try
            {
                await Task.WhenAll(process.WaitForExitAsync(), outputTask, errorTask)
                    .WaitAsync(_timeout, cancellationToken)
                    .ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    return [];
                }

                var results = ParseDockerOutput(await outputTask.ConfigureAwait(false));
                cancellationToken.ThrowIfCancellationRequested();
                return results;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await CleanupAsync(process, outputTask, errorTask).ConfigureAwait(false);
                throw;
            }
            catch
            {
                await CleanupAsync(process, outputTask, errorTask).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return [];
            }
        }
    }

    private static async Task CleanupAsync(Process process, Task<string>? outputTask, Task<string>? errorTask)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 子进程可能已退出或无法结束，继续做有界清理。
        }

        var pending = new List<Task>(3) { process.WaitForExitAsync() };
        if (outputTask is not null)
        {
            pending.Add(outputTask);
        }

        if (errorTask is not null)
        {
            pending.Add(errorTask);
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(CleanupTimeout).ConfigureAwait(false);
        }
        catch
        {
            // 清理等待有上限，避免调用无限阻塞。
        }
    }

    private static List<PortMonitor.Models.PortOccupancyInfo> ParseDockerOutput(string output)
    {
        var results = new List<PortMonitor.Models.PortOccupancyInfo>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tabIndex = line.IndexOf('\t');
            if (tabIndex <= 0)
            {
                continue;
            }

            var containerName = line[..tabIndex].Trim();
            var portsPart = line[(tabIndex + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(portsPart) || portsPart == "<none>")
            {
                continue;
            }

            foreach (Match match in PortMappingRegex().Matches(portsPart))
            {
                var hostBinding = match.Groups[1].Value;
                var hostPort = int.Parse(match.Groups[2].Value);
                var containerPort = int.Parse(match.Groups[3].Value);
                var protocol = match.Groups[4].Value.ToUpperInvariant();
                var hostAddress = hostBinding.Contains(':')
                    ? hostBinding[..hostBinding.LastIndexOf(':')]
                    : hostBinding;

                if (hostAddress is "[::]" or "::")
                {
                    hostAddress = "::";
                }

                results.Add(new PortMonitor.Models.PortOccupancyInfo
                {
                    Protocol = protocol,
                    LocalAddress = hostAddress,
                    LocalPort = hostPort,
                    RemoteAddress = containerName,
                    RemotePort = containerPort,
                    State = "Docker 映射",
                    ProcessId = 0,
                    ProcessName = $"docker ({containerName})",
                    ProcessPath = $"容器: {containerName} → {containerPort}/{protocol.ToLowerInvariant()}",
                    SourceKind = PortMonitor.Models.PortSourceKind.DockerPublished,
                    ContainerName = containerName
                });
            }
        }

        return results;
    }
}
