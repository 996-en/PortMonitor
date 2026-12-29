using System.Reflection;
using PortMonitor.Models;
using PortMonitor.Services;
using PortMonitor.ViewModels;

/// <summary>批量勾选回归测试：只注入假数据，不执行真实扫描、结束进程或 WinNAT 操作。</summary>
internal static class SelectionBatchTests
{
    public static void Run()
    {
        Exception? error = null;
        var thread = new Thread(() => { try { RunOnSta(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("批量勾选测试失败：" + error.Message, error);
        Console.WriteLine("Batch selection tests passed.");
    }

    private static void RunOnSta()
    {
        var settings = new SettingsService();
        settings.Current.AutoRefreshEnabled = false; // 禁止启动写回真实配置；不调用 Load/Save。
        using var vm = new MainViewModel(new FakeScanner(), new FakeKillService(), settings, new ThemeService(settings));
        var notifications = 0;
        vm.KillProcessCommand.CanExecuteChanged += (_, _) => notifications++;
        var ports = CreatePorts(4000, 1000);
        InjectPorts(vm, ports);
        vm.ProtocolFilter = "TCP";
        var tcp = ports.Where(p => p.Protocol == "TCP").ToList();
        var udp = ports.Where(p => p.Protocol == "UDP").ToList();
        Check(vm.FilteredCount == 4000, "TCP 筛选后应可见 4000 条");

        notifications = 0;
        vm.IsAllFilteredSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 4000 && vm.IsAllFilteredSelected == true, "全选应只通知 1 次并选中 4000 条");
        Check(tcp.All(p => p.IsSelected) && udp.All(p => !p.IsSelected), "全选应只作用于可见 TCP 行");
        notifications = 0;
        vm.IsAllFilteredSelected = false;
        Check(notifications == 1 && vm.SelectedCount == 0 && vm.IsAllFilteredSelected == false && ports.All(p => !p.IsSelected), "取消全选应只通知 1 次并清空选择");
        notifications = 0;
        tcp[0].IsSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 1 && vm.IsAllFilteredSelected is null, "单行勾选应通知 1 次并进入部分选中");
        notifications = 0;
        tcp[1].IsSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 2 && vm.IsAllFilteredSelected is null, "第二行勾选应通知 1 次并保持部分选中");
        notifications = 0;
        vm.IsAllFilteredSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 4000 && tcp.All(p => p.IsSelected), "部分选中后全选应只通知 1 次");

        // 替换成相同内容的新行：已勾选恢复，取消后不再复现。
        var replaced = CreatePorts(4000, 1000);
        InjectPorts(vm, replaced);
        Check(vm.SelectedCount == 4000 && replaced.Where(p => p.Protocol == "TCP").All(p => p.IsSelected), "替换数据后应恢复勾选");
        notifications = 0;
        vm.IsAllFilteredSelected = false;
        Check(notifications == 1 && vm.SelectedCount == 0, "替换后取消全选应只通知 1 次");
        var afterCancel = CreatePorts(4000, 1000);
        InjectPorts(vm, afterCancel);
        Check(afterCancel.All(p => !p.IsSelected) && vm.SelectedCount == 0, "取消后替换数据不应复现选择");

        // 隐藏行保留，批量操作只影响当前可见行。
        var hiddenTcp = afterCancel.First(p => p.Protocol == "TCP");
        hiddenTcp.IsSelected = true;
        vm.ProtocolFilter = "UDP";
        Check(vm.FilteredCount == 1000 && vm.SelectedCount == 1 && hiddenTcp.IsSelected && vm.IsAllFilteredSelected == false, "切换筛选后隐藏行勾选应保留");
        notifications = 0;
        vm.IsAllFilteredSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 1001 && vm.IsAllFilteredSelected == true, "筛选后全选应只通知 1 次并保留隐藏选择");
        Check(afterCancel.Count(p => p.IsSelected) == 1001 && afterCancel.Where(p => p.Protocol == "UDP").All(p => p.IsSelected), "应勾选可见行并保留隐藏选择");
        vm.ProtocolFilter = "全部";
        Check(vm.FilteredCount == 5000 && vm.SelectedCount == 1001 && vm.IsAllFilteredSelected is null, "恢复全部筛选后应保留 1001 条选择");
        vm.IsAllFilteredSelected = false;
        Check(vm.SelectedCount == 0, "全部取消后选择应清空");

        // 用搜索触发空结果。
        vm.SearchText = "no-such-port-xyz";
        Check(vm.FilteredCount == 0 && vm.SelectedCount == 0, "无匹配搜索应得到空结果");
        notifications = 0;
        vm.IsAllFilteredSelected = true;
        Check(notifications == 1 && vm.SelectedCount == 0 && vm.IsAllFilteredSelected == false, "空结果全选应只通知 1 次且不保持全选");
        vm.SearchText = string.Empty;
        Check(vm.FilteredCount == 5000, "清空搜索应恢复全部 5000 条");
    }

    private static List<PortOccupancyInfo> CreatePorts(int tcpCount, int udpCount) =>
        Enumerable.Range(0, tcpCount).Select(i => CreatePort("TCP", i + 1, 1000 + i))
            .Concat(Enumerable.Range(0, udpCount).Select(i => CreatePort("UDP", tcpCount + i + 1, 100_000 + i))).ToList();

    private static PortOccupancyInfo CreatePort(string protocol, int port, int pid) => new()
    {
        Protocol = protocol, LocalAddress = "0.0.0.0", LocalPort = port, RemoteAddress = "*", RemotePort = 0,
        State = "监听", ProcessId = pid, ProcessName = "test-process", ProcessPath = @"C:\test\test-process.exe"
    };

    private static void InjectPorts(MainViewModel vm, IReadOnlyList<PortOccupancyInfo> ports) =>
        typeof(MainViewModel).GetMethod("ReplacePortResults", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [ports]);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FakeScanner : IPortScanner
    {
        public Task<IReadOnlyList<PortOccupancyInfo>> ScanAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("测试禁止真实扫描");
    }

    private sealed class FakeKillService : IProcessKillService
    {
        public Task<KillProcessResult> KillAsync(PortOccupancyInfo target, bool confirm = true, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("测试禁止结束进程");
        public Task<KillBatchResult> KillBatchAsync(IReadOnlyList<PortOccupancyInfo> targets, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("测试禁止结束进程");
    }
}
