using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PortMonitor.Models;

/// <summary>
/// 端口占用信息。
/// </summary>
public sealed partial class PortOccupancyInfo : ObservableObject
{
    public required string Protocol { get; init; }
    public required string LocalAddress { get; init; }
    public int LocalPort { get; init; }
    public required string RemoteAddress { get; init; }
    public int RemotePort { get; init; }
    public required string State { get; init; }
    public int ProcessId { get; init; }
    public required string ProcessName { get; init; }
    public string ProcessPath { get; init; } = string.Empty;
    public PortSourceKind SourceKind { get; init; } = PortSourceKind.WindowsTcp;
    public string ContainerName { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    public string DisplayPort => LocalPort.ToString();
    public string DisplayEndpoint => $"{LocalAddress}:{LocalPort}";

    public string DisplayRemoteEndpoint =>
        RemotePort > 0 || (RemoteAddress is not ("*" or "0.0.0.0" or "::" or "-"))
            ? $"{RemoteAddress}:{RemotePort}"
            : "—";

    public string DisplayProcessName =>
        string.IsNullOrWhiteSpace(ProcessName) ? "—" : ProcessName;

    public string DisplayProcessId =>
        ProcessId <= 0 ? "—" : ProcessId.ToString(CultureInfo.InvariantCulture);

    public string DisplayProcessPath =>
        !string.IsNullOrWhiteSpace(ProcessPath)
            ? ProcessPath
            : ProcessId <= 0
                ? "(系统进程，无路径)"
                : "(无法获取路径，可尝试以管理员身份运行)";

    public bool HasCopyablePath => !string.IsNullOrWhiteSpace(ProcessPath);

    public string DisplaySource => SourceKind switch
    {
        PortSourceKind.DockerPublished => "Docker 映射",
        _ => "Windows 连接表"
    };

    public bool IsDockerMapping => SourceKind == PortSourceKind.DockerPublished;
    public bool CanKillProcess => SourceKind == PortSourceKind.WindowsTcp && ProcessId > 0;

    public string MergeKey => $"{Protocol}:{LocalPort}:{LocalAddress}";

    /// <summary>
    /// 用于刷新后恢复勾选与行选中，按协议+本地端点+进程 ID 匹配。
    /// </summary>
    public string SelectionKey => $"{Protocol}|{LocalAddress}|{LocalPort}|{ProcessId}";
}
