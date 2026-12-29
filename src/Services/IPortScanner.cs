using PortMonitor.Models;

namespace PortMonitor.Services;

/// <summary>
/// 端口扫描服务接口。
/// </summary>
public interface IPortScanner
{
    /// <summary>
    /// 异步扫描本机端口占用情况。
    /// </summary>
    Task<IReadOnlyList<PortOccupancyInfo>> ScanAsync(CancellationToken cancellationToken = default);
}
