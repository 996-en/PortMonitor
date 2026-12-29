using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using PortMonitor.Models;
using PortMonitor.Services;
using PortMonitor.ViewModels;
/// <summary>刷新重入与设置加载/应用回归测试：只用假服务、可控任务和临时设置文件。</summary>
internal static class RefreshSettingsTests
{
    private static readonly List<string> TempDirs = [];
    public static void Run()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await RunAllAsync(); } catch (Exception ex) { error = ex; } finally { frame.Continue = false; }
                }));
                Dispatcher.PushFrame(frame);
            }
            catch (Exception ex) { error = ex; }
            finally { foreach (var dir in TempDirs) try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is not null) throw new InvalidOperationException("刷新与设置测试失败：" + error.Message, error);
        Console.WriteLine("Refresh and settings tests passed.");
    }
    private static async Task RunAllAsync()
    {
        var tests = new (string Name, Func<Task> Test)[]
        {
            ("刷新重入与旧任务隔离", RefreshConcurrencyAsync),
            ("加载配置不写回、不预览，交互预览与取消正常", SettingsLoadAsync),
            ("保存与重置只应用一次主题和刷新配置", SettingsSaveResetOnceAsync),
            ("主界面开关持久化与设置保存集成", MainSettingsIntegrationAsync),
        };
        var failures = new List<string>();
        foreach (var (name, test) in tests)
        {
            try { await test(); Console.WriteLine($"PASS: {name}"); }
            catch (Exception ex) { failures.Add($"{name}：{ex.Message}"); Console.WriteLine($"FAIL: {name}：{ex.Message}"); }
        }
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(" | ", failures));
    }
    private static async Task RefreshConcurrencyAsync()
    {
        var f = new Fixture(s => s.AutoRefreshEnabled = false); using var vm = f.CreateVm();
        var running = InvokeRefresh(vm, "Auto"); var tick = vm.HandleAutoRefreshTickAsync();
        if (tick.IsCompleted) await tick;
        Check(f.Services.Scans.Count == 1 && !f.Services.Scans[0].Token.IsCancellationRequested, "忙时定时器应跳过且不取消当前刷新");
        f.Services.Scans[0].Complete(); await running; Check(!vm.IsRefreshing, "刷新结束应解除忙状态");
        var lastRefresh = vm.LastRefreshTime; var oldRefresh = InvokeRefresh(vm, "Manual"); var newRefresh = InvokeRefresh(vm, "Manual");
        Check(f.Services.Scans.Count == 3 && f.Services.Scans[1].Token.IsCancellationRequested && !f.Services.Scans[2].Token.IsCancellationRequested,
            "忙时显式刷新应启动并取消旧刷新");
        f.Services.Scans[1].Complete(Port(1111)); await oldRefresh;
        Check(vm.AllPorts.Count == 0 && vm.IsRefreshing && vm.ShowRefreshOverlay && vm.StatusMessage.StartsWith("正在刷新") && vm.LastRefreshTime == lastRefresh,
            "旧刷新晚到不得改动新刷新界面状态");
        f.Services.Scans[2].Complete(Port(2222)); await newRefresh;
        Check(vm.AllPorts.Count == 1 && vm.AllPorts[0].LocalPort == 2222 && !vm.IsRefreshing && !vm.ShowRefreshOverlay, "新刷新应正常展示并收尾");
        var f2 = new Fixture(s => s.AutoRefreshEnabled = false); f2.Services.ImmediateScan = true; f2.Services.ImmediateExcluded = false;
        using var vm2 = f2.CreateVm();
        var oldExcludedRefresh = InvokeRefresh(vm2, "Auto"); var newExcludedRefresh = InvokeRefresh(vm2, "Manual");
        Check(f2.Services.Reads.Count == 2 && f2.Services.Reads[0].Token.IsCancellationRequested, "新刷新应取消旧排除范围读取");
        f2.Services.Reads[0].Result.TrySetResult(new(ExcludedPortRangeReadStatus.Success,
            [new ExcludedPortRangeInfo { Protocol = "TCP", IpFamily = "ipv4", StartPort = 8000, NumberOfPorts = 10 }], null));
        await oldExcludedRefresh;
        Check(vm2.ExcludedPortRanges.Count == 0 && !vm2.ExcludedPortStatusMessage.Contains("最近读取") && vm2.IsRefreshing && vm2.ShowRefreshOverlay,
            "旧排除范围读取不得改动新刷新");
        f2.Services.Reads[1].Result.TrySetResult(new(ExcludedPortRangeReadStatus.Success, [], null));
        await newExcludedRefresh;
        Check(!vm2.IsRefreshing && !vm2.ShowRefreshOverlay && vm2.ExcludedPortRanges.Count == 0 && vm2.ExcludedPortStatusMessage.Contains("0"),
            "新刷新应展示自己的排除范围结果");
    }
    private static Task SettingsLoadAsync()
    {
        var missingPath = CreateSettingsPath(); var missingSettings = new SettingsService(missingPath);
        var missingSaves = 0; missingSettings.SettingsChanged += (_, _) => missingSaves++;
        var defaults = missingSettings.Load();
        Check(defaults.AutoRefreshEnabled && defaults.AutoRefreshIntervalSeconds == 5 && !File.Exists(missingPath) && missingSaves == 0,
            "加载不存在的设置不应写回默认文件");
        var path = CreateSettingsPath(); const string original = """{"autoRefreshEnabled":true,"autoRefreshIntervalSeconds":7}""";
        File.WriteAllText(path, original, new UTF8Encoding(false));
        var settings = LoadSettings(path); var theme = new CountingThemeService(settings); var saves = 0;
        settings.SettingsChanged += (_, _) => saves++; var services = new FakeServices();
        using var mainVm = new MainViewModel(services, services, settings, theme, services, services);
        Check(saves == 0 && File.ReadAllText(path) == original && mainVm.AutoRefreshEnabled && Timer(mainVm).Interval == TimeSpan.FromSeconds(7) && theme.ApplyCount == 0,
            "主界面加载配置不应写回、改写文件或触发主题预览");
        var f = new Fixture(s => { s.ThemeMode = ThemeMode.Light; s.AutoRefreshEnabled = false; });
        var vm = f.CreateSettingsVm();
        Check(f.Theme.ApplyCount == 0 && vm.ThemeMode == ThemeMode.Light && vm.AccentColor == "#2563EB", "加载配置不应 Preview");
        vm.LoadFromCurrent(); Check(f.Theme.ApplyCount == 0, "重新加载配置不应 Preview");
        var fileBefore = File.ReadAllText(f.Path); vm.ThemeMode = ThemeMode.Dark;
        Check(f.Theme.ApplyCount == 1 && f.Theme.LastApplied?.ThemeMode == ThemeMode.Dark && File.ReadAllText(f.Path) == fileBefore,
            "交互主题应预览一次且不写回");
        vm.AccentColor = "#16A34A";
        Check(f.Theme.ApplyCount == 2 && f.Theme.LastApplied?.AccentColor == "#16A34A", "交互强调色应预览一次");
        vm.CancelAndBackCommand.Execute(null);
        Check(vm.ThemeMode == ThemeMode.Light && vm.AccentColor == "#2563EB" && f.Theme.ApplyCount == 3
            && f.Theme.LastApplied?.ThemeMode == ThemeMode.Light && f.RefreshCalls == 0 && f.NavCalls == 1 && File.ReadAllText(f.Path) == fileBefore,
            "取消应恢复字段并只恢复一次已保存主题");
        return Task.CompletedTask;
    }
    private static Task SettingsSaveResetOnceAsync()
    {
        var saveFixture = new Fixture(s => { s.ThemeMode = ThemeMode.Light; s.AutoRefreshEnabled = false; });
        var saveVm = saveFixture.CreateSettingsVm();
        saveVm.ThemeMode = ThemeMode.Dark; saveVm.AccentColor = "#16A34A"; saveVm.FontSize = FontSizeOption.Large;
        saveVm.AutoRefreshIntervalSeconds = 12; saveVm.AutoRefreshEnabled = true;
        var applyBeforeSave = saveFixture.Theme.ApplyCount; var saveEvents = 0;
        saveFixture.Settings.SettingsChanged += (_, _) => saveEvents++; saveVm.SaveAndBackCommand.Execute(null);
        Check(saveFixture.Theme.ApplyCount == applyBeforeSave + 1 && saveFixture.Theme.LastApplied is
            { ThemeMode: ThemeMode.Dark, AccentColor: "#16A34A", FontSize: FontSizeOption.Large, AutoRefreshIntervalSeconds: 12, AutoRefreshEnabled: true }
            && saveFixture.RefreshCalls == 1 && saveFixture.NavCalls == 1 && saveEvents == 1, "保存应只应用一次主题和刷新配置并写一次");
        var saved = LoadSettings(saveFixture.Path).Current;
        Check(saved.ThemeMode == ThemeMode.Dark && saved.AccentColor == "#16A34A" && saved.FontSize == FontSizeOption.Large
            && saved.AutoRefreshIntervalSeconds == 12 && saved.AutoRefreshEnabled, "保存应写入最终配置");

        var resetFixture = new Fixture(s =>
        { s.ThemeMode = ThemeMode.Dark; s.AccentColor = "#16A34A"; s.FontSize = FontSizeOption.Large; s.AutoRefreshIntervalSeconds = 12; s.AutoRefreshEnabled = false; });
        var resetVm = resetFixture.CreateSettingsVm();
        resetVm.ThemeMode = ThemeMode.Light; resetVm.AutoRefreshIntervalSeconds = 30; resetVm.AutoRefreshEnabled = true;
        var applyBeforeReset = resetFixture.Theme.ApplyCount; var resetEvents = 0;
        resetFixture.Settings.SettingsChanged += (_, _) => resetEvents++; resetVm.ResetCommand.Execute(null);
        var def = AppSettings.CreateDefault(); var applied = resetFixture.Theme.LastApplied;
        Check(resetFixture.Theme.ApplyCount == applyBeforeReset + 1 && applied is not null && applied.ThemeMode == def.ThemeMode && applied.AccentColor == def.AccentColor
            && applied.FontSize == def.FontSize && applied.AutoRefreshIntervalSeconds == def.AutoRefreshIntervalSeconds
            && applied.AutoRefreshEnabled == def.AutoRefreshEnabled && resetFixture.RefreshCalls == 1 && resetFixture.NavCalls == 0 && resetEvents == 1,
            "重置应只应用一次默认主题和刷新配置并写一次");
        Check(resetVm.ThemeMode == def.ThemeMode && resetVm.AccentColor == def.AccentColor && resetVm.FontSize == def.FontSize
            && resetVm.AutoRefreshIntervalSeconds == def.AutoRefreshIntervalSeconds && resetVm.AutoRefreshEnabled == def.AutoRefreshEnabled,
            "重置后界面字段应为默认值");
        var resetSaved = LoadSettings(resetFixture.Path).Current;
        Check(resetSaved.ThemeMode == def.ThemeMode && resetSaved.AccentColor == def.AccentColor && resetSaved.FontSize == def.FontSize
            && resetSaved.AutoRefreshIntervalSeconds == def.AutoRefreshIntervalSeconds && resetSaved.AutoRefreshEnabled == def.AutoRefreshEnabled, "重置应写入默认配置");
        return Task.CompletedTask;
    }
    private static Task MainSettingsIntegrationAsync()
    {
        var f = new Fixture(s => { s.AutoRefreshEnabled = false; s.AutoRefreshIntervalSeconds = 5; }); using var vm = f.CreateVm();
        var saves = 0; f.Settings.SettingsChanged += (_, _) => saves++; var before = f.Theme.ApplyCount;
        vm.AutoRefreshEnabled = true;
        Check(saves == 1 && Timer(vm).IsEnabled && f.Theme.ApplyCount == before, "开启开关应只持久化一次且不重应用主题");
        Check(LoadSettings(f.Path).Current.AutoRefreshEnabled, "开启应写入配置");
        vm.AutoRefreshEnabled = false;
        Check(saves == 2 && !Timer(vm).IsEnabled, "关闭开关应只持久化一次并停定时器");
        Check(!LoadSettings(f.Path).Current.AutoRefreshEnabled, "关闭应写入配置");

        var g = new Fixture(s => { s.ThemeMode = ThemeMode.Light; s.AutoRefreshEnabled = false; }); using var mainVm = g.CreateVm();
        var mainSaves = 0; g.Settings.SettingsChanged += (_, _) => mainSaves++; var applyBefore = g.Theme.ApplyCount;
        mainVm.OpenSettingsCommand.Execute(null);
        Check(mainVm.CurrentPage == AppPage.Settings && g.Theme.ApplyCount == applyBefore, "打开设置加载不应预览");
        mainVm.Settings.AutoRefreshIntervalSeconds = 10; mainVm.Settings.AutoRefreshEnabled = true;
        mainVm.Settings.SaveAndBackCommand.Execute(null);
        Check(mainSaves == 1 && g.Theme.ApplyCount == applyBefore + 1 && mainVm.CurrentPage == AppPage.Main && mainVm.AutoRefreshEnabled
            && Timer(mainVm).Interval == TimeSpan.FromSeconds(10) && Timer(mainVm).IsEnabled, "保存设置应只应用一次主题和刷新配置且不写回循环");
        var persisted = LoadSettings(g.Path).Current;
        Check(persisted.AutoRefreshIntervalSeconds == 10 && persisted.AutoRefreshEnabled, "保存应写入刷新配置");
        return Task.CompletedTask;
    }
    private static SettingsService LoadSettings(string path)
    { var settings = new SettingsService(path); settings.Load(); return settings; }

    private static string CreateSettingsPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PortMonitor-RefreshSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir); TempDirs.Add(dir); return Path.Combine(dir, "settings.json");
    }

    private static DispatcherTimer Timer(MainViewModel vm) =>
        (DispatcherTimer)typeof(MainViewModel).GetField("_autoRefreshTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
    private static Task InvokeRefresh(MainViewModel vm, string name) =>
        (Task)typeof(MainViewModel).GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, [Enum.Parse(typeof(MainViewModel).GetNestedType("RefreshKind", BindingFlags.NonPublic)!, name)])!;
    private static PortOccupancyInfo Port(int port) => new()
    { Protocol = "TCP", LocalAddress = "0.0.0.0", LocalPort = port, RemoteAddress = "*", RemotePort = 0, State = "监听", ProcessId = 1000 + port, ProcessName = "test" };
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    private sealed class Fixture
    {
        public Fixture(Action<AppSettings>? configure = null)
        {
            Path = CreateSettingsPath();
            if (configure is not null) { var values = AppSettings.CreateDefault(); configure(values); new SettingsService(Path).Save(values); }
            Settings = LoadSettings(Path); Theme = new CountingThemeService(Settings);
        }
        public string Path { get; }
        public SettingsService Settings { get; }
        public CountingThemeService Theme { get; }
        public FakeServices Services { get; } = new();
        public int RefreshCalls { get; private set; }
        public int NavCalls { get; private set; }
        public MainViewModel CreateVm() => new(Services, Services, Settings, Theme, Services, Services);
        public SettingsViewModel CreateSettingsVm() => new(Settings, Theme, () => RefreshCalls++, () => NavCalls++);
    }

    private sealed class CountingThemeService(SettingsService settings) : ThemeService(settings)
    {
        public int ApplyCount { get; private set; }
        public AppSettings? LastApplied { get; private set; }
        public override void Apply(AppSettings settings) { ApplyCount++; LastApplied = settings; base.Apply(settings); }
    }

    private sealed class FakeServices : IPortScanner, IExcludedPortRangeService, IProcessKillService, IWinNatService
    {
        public List<ScanCall> Scans { get; } = [];
        public List<ReadCall> Reads { get; } = [];
        public bool ImmediateScan { get; set; }
        public bool ImmediateExcluded { get; set; } = true;
        public Task<IReadOnlyList<PortOccupancyInfo>> ScanAsync(CancellationToken token = default)
        {
            if (ImmediateScan) return Task.FromResult<IReadOnlyList<PortOccupancyInfo>>([]);
            var call = new ScanCall(token); Scans.Add(call); return call.Result.Task;
        }
        public Task<ExcludedPortRangeReadResult> ReadAsync(CancellationToken token = default)
        {
            if (ImmediateExcluded) return Task.FromResult(new ExcludedPortRangeReadResult(ExcludedPortRangeReadStatus.Success, [], null));
            var call = new ReadCall(token); Reads.Add(call); return call.Result.Task;
        }
        public Task<ExcludedPortRangeRemoveResult> RemoveAsync(ExcludedPortRangeInfo range, CancellationToken token = default) => throw new InvalidOperationException("测试禁止修改排除范围");
        public Task<KillProcessResult> KillAsync(PortOccupancyInfo target, bool confirm = true, CancellationToken token = default) => throw new InvalidOperationException("测试禁止结束进程");
        public Task<KillBatchResult> KillBatchAsync(IReadOnlyList<PortOccupancyInfo> targets, CancellationToken token = default) => throw new InvalidOperationException("测试禁止结束进程");
        public Task<WinNatStatusResult> QueryStatusAsync(CancellationToken token = default) => Task.FromResult(new WinNatStatusResult(WinNatServiceState.Running));
        public Task<WinNatOperationResult> StartAsync(CancellationToken token = default) => throw new InvalidOperationException("测试禁止操作 WinNAT");
        public Task<WinNatOperationResult> StopAsync(CancellationToken token = default) => throw new InvalidOperationException("测试禁止操作 WinNAT");
        public WinNatPauseState? LoadPauseState() => null;
        public void SavePauseState(WinNatPauseState state) => throw new InvalidOperationException("测试禁止操作 WinNAT");
        public void ClearPauseState() => throw new InvalidOperationException("测试禁止操作 WinNAT");

        public sealed class ScanCall(CancellationToken token)
        {
            public CancellationToken Token { get; } = token;
            public TaskCompletionSource<IReadOnlyList<PortOccupancyInfo>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Complete(params PortOccupancyInfo[] ports) => Result.TrySetResult(ports);
        }
        public sealed class ReadCall(CancellationToken token)
        {
            public CancellationToken Token { get; } = token;
            public TaskCompletionSource<ExcludedPortRangeReadResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
