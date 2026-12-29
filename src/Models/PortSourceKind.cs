namespace PortMonitor.Models;

/// <summary>
/// 端口数据来源。
/// </summary>
public enum PortSourceKind
{
    /// <summary>Windows TCP/UDP 连接表。</summary>
    WindowsTcp,

    /// <summary>Docker 声明的端口映射。</summary>
    DockerPublished
}
