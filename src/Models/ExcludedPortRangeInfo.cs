using CommunityToolkit.Mvvm.ComponentModel;

namespace PortMonitor.Models;

/// <summary>Windows 当前生效的 excludedportrange 范围。</summary>
public sealed partial class ExcludedPortRangeInfo : ObservableObject
{
    public required string Protocol { get; init; }
    public required string IpFamily { get; init; }
    public int StartPort { get; init; }
    public int NumberOfPorts { get; init; }
    public bool IsAdministratorExcluded { get; init; }
    public int EndPort => StartPort + NumberOfPorts - 1;
    public bool Contains(int port) => port >= StartPort && port <= EndPort;
    public string DisplayRange => NumberOfPorts == 1 ? $"{StartPort}" : $"{StartPort}–{EndPort}";
    public string DisplayAdminFlag => IsAdministratorExcluded ? "管理员排除" : "未标记管理员排除";
}
