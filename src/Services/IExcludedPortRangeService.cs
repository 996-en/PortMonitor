using PortMonitor.Models;

namespace PortMonitor.Services;

public enum ExcludedPortRangeReadStatus { Success, Failed, TimedOut }
public enum ExcludedPortRangeRemoveStatus { Removed, NotFound, Failed, TimedOut, UacCancelled }

public sealed record ExcludedPortRangeReadResult(
    ExcludedPortRangeReadStatus Status,
    IReadOnlyList<ExcludedPortRangeInfo> Ranges,
    string? Error = null);

public sealed record ExcludedPortRangeRemoveResult(
    ExcludedPortRangeRemoveStatus Status,
    string? Error = null);

public interface IExcludedPortRangeService
{
    Task<ExcludedPortRangeReadResult> ReadAsync(CancellationToken cancellationToken = default);
    Task<ExcludedPortRangeRemoveResult> RemoveAsync(ExcludedPortRangeInfo range, CancellationToken cancellationToken = default);
}
