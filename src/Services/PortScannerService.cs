using System.Diagnostics;
using PortMonitor.Helpers;
using PortMonitor.Models;
using PortMonitor.Native;

namespace PortMonitor.Services;

/// <summary>
/// 合并 Windows 连接表与 Docker 端口映射的扫描服务。
/// </summary>
public sealed class PortScannerService : IPortScanner
{
    private readonly DockerPortScanner _dockerScanner = new();

    public Task<IReadOnlyList<PortOccupancyInfo>> ScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ScanInternalAsync(cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<PortOccupancyInfo>> ScanInternalAsync(CancellationToken cancellationToken)
    {
        var rawEntries = IpHelperNative.GetAllEntries();
        var processCache = new Dictionary<int, (string Name, string Path)>();
        var results = new List<PortOccupancyInfo>(rawEntries.Count);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in rawEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (processName, processPath) = ResolveProcess(entry.ProcessId, processCache);
            var item = new PortOccupancyInfo
            {
                Protocol = entry.Protocol,
                LocalAddress = entry.LocalAddress,
                LocalPort = entry.LocalPort,
                RemoteAddress = entry.RemoteAddress,
                RemotePort = entry.RemotePort,
                State = entry.State,
                ProcessId = entry.ProcessId,
                ProcessName = processName,
                ProcessPath = processPath,
                SourceKind = PortSourceKind.WindowsTcp
            };

            results.Add(item);
            seenKeys.Add(item.MergeKey);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dockerEntries = await _dockerScanner.ScanAsync(cancellationToken).ConfigureAwait(false);

        foreach (var dockerEntry in dockerEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (seenKeys.Contains(dockerEntry.MergeKey))
            {
                continue;
            }

            results.Add(dockerEntry);
            seenKeys.Add(dockerEntry.MergeKey);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return results
            .OrderBy(p => p.LocalPort)
            .ThenBy(p => p.Protocol)
            .ThenBy(p => p.ProcessName)
            .ToList();
    }

    private static (string Name, string Path) ResolveProcess(int processId, Dictionary<int, (string Name, string Path)> cache)
    {
        if (processId <= 0)
        {
            return ("(系统)", string.Empty);
        }

        if (cache.TryGetValue(processId, out var cached))
        {
            return cached;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            var name = process.ProcessName;
            var path = ProcessPathHelper.TryGetProcessPath(process);

            var resolved = (name, path);
            cache[processId] = resolved;
            return resolved;
        }
        catch
        {
            var unresolved = ("(无法访问)", string.Empty);
            cache[processId] = unresolved;
            return unresolved;
        }
    }
}
