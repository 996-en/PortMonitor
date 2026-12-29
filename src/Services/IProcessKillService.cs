using PortMonitor.Models;



namespace PortMonitor.Services;



/// <summary>

/// 结束进程操作结果。

/// </summary>

public enum KillProcessResult

{

    /// <summary>成功结束进程。</summary>

    Success,



    /// <summary>结束进程失败。</summary>

    Failed,



    /// <summary>用户取消操作。</summary>

    Cancelled,



    /// <summary>权限不足，需要提权。</summary>

    AccessDeniedNeedsElevation,



    /// <summary>提权后成功结束进程。</summary>

    ElevatedSuccess,



    /// <summary>提权后仍无法结束进程。</summary>

    ElevatedFailed

}



/// <summary>

/// 批量结束进程结果。

/// </summary>

public readonly record struct KillBatchResult(int SuccessCount, int FailedCount, bool Cancelled);



/// <summary>

/// 进程结束服务接口。

/// </summary>

public interface IProcessKillService

{

    /// <summary>

    /// 结束占用端口的进程，必要时按需 UAC 提权。

    /// </summary>

    Task<KillProcessResult> KillAsync(

        PortOccupancyInfo target,

        bool confirm = true,

        CancellationToken cancellationToken = default);



    /// <summary>

    /// 批量结束进程，相同 PID 只处理一次，提权仅弹一次 UAC。

    /// </summary>

    Task<KillBatchResult> KillBatchAsync(

        IReadOnlyList<PortOccupancyInfo> targets,

        CancellationToken cancellationToken = default);

}


