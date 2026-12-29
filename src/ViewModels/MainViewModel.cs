using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PortMonitor.Helpers;
using PortMonitor.Models;
using PortMonitor.Services;
using Serilog;

namespace PortMonitor.ViewModels;

/// <summary>
/// 主窗口视图模型，负责端口列表展示、搜索过滤、刷新与结束进程。
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IPortScanner _portScanner;
    private readonly IProcessKillService _processKillService;
    private readonly IExcludedPortRangeService _excludedPortRangeService;
    private readonly IWinNatService _winNatService;
    private readonly SettingsService _settingsService;
    private readonly ThemeService _themeService;
    private readonly SemaphoreSlim _winNatOperationGate = new(1, 1);
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly ICollectionView _portsView;
    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _excludedPortRefreshCts;
    private bool _isKillOperationInProgress;
    private bool _isDisposed;
    private bool _isApplyingRefreshSettings;
    private readonly List<ExcludedPortRangeInfo> _allExcludedPortRanges = [];
    private DateTime _lastExcludedPortReadUtc = DateTime.MinValue;
    private string? _detailPortKey;
    private bool _suppressSelectAllUpdate;
    private bool _isBulkSelectionUpdate;

    public MainViewModel()
        : this(new PortScannerService(), new ProcessKillService(), AppServices.Settings, AppServices.Theme, new ExcludedPortRangeService(), new WinNatService())
    {
    }

    public MainViewModel(
        IPortScanner portScanner,
        IProcessKillService processKillService,
        SettingsService settingsService,
        ThemeService themeService,
        IExcludedPortRangeService? excludedPortRangeService = null,
        IWinNatService? winNatService = null)
    {
        _portScanner = portScanner;
        _processKillService = processKillService;
        _excludedPortRangeService = excludedPortRangeService ?? new ExcludedPortRangeService();
        _winNatService = winNatService ?? new WinNatService();
        _settingsService = settingsService;
        _themeService = themeService;

        AllPorts = [];
        _portsView = CollectionViewSource.GetDefaultView(AllPorts);
        _portsView.Filter = FilterPort;

        _autoRefreshTimer = new DispatcherTimer();
        _autoRefreshTimer.Tick += OnAutoRefreshTimerTick;

        Settings = new SettingsViewModel(
            _settingsService,
            _themeService,
            ApplyRefreshSettings,
            NavigateToMain);

        ApplyRefreshSettings();
    }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<PortOccupancyInfo> AllPorts { get; }

    public ObservableCollection<ExcludedPortRangeInfo> ExcludedPortRanges { get; } = [];

    public ICollectionView PortsView => _portsView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMainPage))]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage))]
    private AppPage _currentPage = AppPage.Main;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _protocolFilter = "全部";

    [ObservableProperty]
    private PortOccupancyInfo? _detailPort;

    [ObservableProperty]
    private bool _autoRefreshEnabled;

    [ObservableProperty]
    private bool _showListenOnly;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _showRefreshOverlay;

    [ObservableProperty]
    private string _statusMessage = "就绪";

    [ObservableProperty]
    private DateTime? _lastRefreshTime;

    [ObservableProperty]
    private string _excludedPortStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _showExcludedPortDiagnostics;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TemporarilyReleasePortCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreWinNatCommand))]
    private bool _isWinNatOperationInProgress;

    [ObservableProperty]
    private bool _winNatPausedByThisApp;

    [ObservableProperty]
    private string _winNatStatusMessage = string.Empty;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _filteredCount;

    [ObservableProperty]
    private int _selectedCount;

    private bool? _isAllFilteredSelected;

    public bool? IsAllFilteredSelected
    {
        get => _isAllFilteredSelected;
        set
        {
            if (_isAllFilteredSelected == value)
            {
                return;
            }

            _isAllFilteredSelected = value;
            OnPropertyChanged();

            if (!_suppressSelectAllUpdate && value is not null)
            {
                SetFilteredSelection(value == true);
            }
        }
    }

    public bool IsMainPage => CurrentPage == AppPage.Main;
    public bool IsSettingsPage => CurrentPage == AppPage.Settings;
    public bool HasPendingWinNatRestore => WinNatPausedByThisApp || _winNatService.LoadPauseState() is not null;

    public Task RestoreWinNatForCloseAsync() => RestoreWinNatAsync();

    public IReadOnlyList<string> ProtocolOptions { get; } = ["全部", "TCP", "UDP"];

    partial void OnSearchTextChanged(string value)
    {
        ApplyFilter();
        ApplyExcludedPortFilter();
    }
    partial void OnProtocolFilterChanged(string value)
    {
        ApplyFilter();
        ApplyExcludedPortFilter();
    }
    partial void OnShowListenOnlyChanged(bool value) => ApplyFilter();

    partial void OnAutoRefreshEnabledChanged(bool value)
    {
        if (_isApplyingRefreshSettings)
        {
            return;
        }

        if (value)
        {
            _autoRefreshTimer.Start();
            Log.Information("已开启自动刷新");
        }
        else
        {
            _autoRefreshTimer.Stop();
            Log.Information("已关闭自动刷新");
        }

        PersistRefreshSettings();
    }

    private async void OnAutoRefreshTimerTick(object? sender, EventArgs e) => await HandleAutoRefreshTickAsync();

    internal Task HandleAutoRefreshTickAsync()
    {
        if (_isDisposed || IsRefreshing || _isKillOperationInProgress)
        {
            return Task.CompletedTask;
        }

        return RefreshAsync(RefreshKind.Auto);
    }

    [RelayCommand]
    private async Task LoadedAsync()
    {
        await CheckWinNatPauseStateAsync();
        if (AutoRefreshEnabled)
        {
            _autoRefreshTimer.Start();
        }

        await RefreshAsync(RefreshKind.Initial);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task ManualRefreshAsync() => RefreshAsync(RefreshKind.Manual);

    [RelayCommand(CanExecute = nameof(CanStartWinNatOperation))]
    private async Task TemporarilyReleasePortAsync(ExcludedPortRangeInfo? range)
    {
        if (range is null) return;
        if (!WinNatReleaseRules.TryGetTargetPort(SearchText, range, out var targetPort))
        {
            WinNatStatusMessage = $"请先在搜索框输入一个被范围 {range.DisplayRange} 覆盖的单个端口，例如 8080。";
            return;
        }
        if (WinNatPausedByThisApp)
        {
            WinNatStatusMessage = "本程序已经暂停 WinNAT，请先启动项目，再点击“恢复 WinNAT”。";
            return;
        }

        if (!await _winNatOperationGate.WaitAsync(0))
        {
            WinNatStatusMessage = "WinNAT 操作正在进行，请稍候。";
            return;
        }
        IsWinNatOperationInProgress = true;
        try
        {
            await TemporarilyReleasePortCoreAsync(range, targetPort);
        }
        finally
        {
            IsWinNatOperationInProgress = false;
            _winNatOperationGate.Release();
        }
    }

    private async Task TemporarilyReleasePortCoreAsync(ExcludedPortRangeInfo range, int targetPort)
    {

        if (MessageBox.Show(
                $"确定临时释放端口 {targetPort} 吗？\n\n程序会暂停整个 Windows NAT 服务（WinNAT），这可能影响 WSL/Docker 网络。请启动项目后，再点击“恢复 WinNAT”。",
                "临时释放端口", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        WinNatStatusResult current;
        try
        {
            current = await _winNatService.QueryStatusAsync();
        }
        catch (Exception ex)
        {
            WinNatStatusMessage = $"查询 WinNAT 当前状态失败，未执行停止操作：{ex.Message}";
            return;
        }
        if (current.State != WinNatServiceState.Running)
        {
            WinNatStatusMessage = current.State == WinNatServiceState.Stopped
                ? "WinNAT 当前已经停止，未执行停止操作，也没有写入本程序的恢复标记。"
                : $"无法确认 WinNAT 当前状态，未执行停止操作：{current.Error ?? "未知错误"}";
            return;
        }

        try
        {
            var pendingState = new WinNatPauseState(targetPort, range.Protocol, range.IpFamily, DateTimeOffset.Now);
            _winNatService.SavePauseState(pendingState);
            WinNatPausedByThisApp = true;
        }
        catch (Exception ex)
        {
            WinNatStatusMessage = $"无法保存 WinNAT 恢复标记，未执行暂停：{ex.Message}";
            return;
        }

        try
        {
        var stop = await _winNatService.StopAsync();
        if (stop.Status != WinNatOperationStatus.Succeeded)
        {
            var afterFailedStop = await _winNatService.QueryStatusAsync();
            if (afterFailedStop.State == WinNatServiceState.Running)
            {
                _winNatService.ClearPauseState();
                WinNatPausedByThisApp = false;
            }
            WinNatStatusMessage = $"暂停 WinNAT 失败：{stop.Error ?? "未知错误"}。"
                + (afterFailedStop.State == WinNatServiceState.Stopped
                    ? "但服务实际已停止，已保留恢复入口。"
                    : afterFailedStop.State == WinNatServiceState.Unknown
                        ? "当前状态无法确认，已保留恢复入口，请检查后恢复。"
                        : "服务仍在运行。");
            return;
        }

        var stoppedState = await _winNatService.QueryStatusAsync();
        if (stoppedState.State != WinNatServiceState.Stopped)
        {
            var restoreAfterUnconfirmedStop = await _winNatService.StartAsync();
            var runningAfterRestore = await _winNatService.QueryStatusAsync();
            var restoredAfterUnconfirmedStop = runningAfterRestore.State == WinNatServiceState.Running;
            WinNatStatusMessage = restoredAfterUnconfirmedStop
                ? "已发送停止命令，但未确认 WinNAT 已停止，已自动恢复。"
                : $"停止后无法确认 WinNAT 状态，且自动恢复失败：{restoreAfterUnconfirmedStop.Error ?? runningAfterRestore?.Error ?? "未知错误"}。请立即点击“恢复 WinNAT”。";
            if (restoredAfterUnconfirmedStop)
            {
                _winNatService.ClearPauseState();
                WinNatPausedByThisApp = false;
            }
            return;
        }

        ExcludedPortRangeReadResult after = new(ExcludedPortRangeReadStatus.Failed, [], "尚未读取");
        var stillExcluded = true;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            after = await _excludedPortRangeService.ReadAsync();
            stillExcluded = after.Status != ExcludedPortRangeReadStatus.Success
                || after.Ranges.Any(r => r.Protocol == range.Protocol && r.Contains(targetPort));
            if (!stillExcluded) break;
            if (attempt < 4) await Task.Delay(500);
        }
        if (stillExcluded)
        {
            var restore = await _winNatService.StartAsync();
            var runningAfterRestore = await _winNatService.QueryStatusAsync();
            var restored = runningAfterRestore.State == WinNatServiceState.Running;
            var reason = after.Status == ExcludedPortRangeReadStatus.Success
                ? $"端口 {targetPort} 仍被 Windows 排除范围覆盖"
                : $"无法确认端口 {targetPort} 是否已释放（排除范围读取失败）";
            WinNatStatusMessage = restored
                ? $"{reason}，已自动恢复 WinNAT。"
                : $"{reason}，且自动恢复 WinNAT 失败：{restore.Error ?? runningAfterRestore?.Error ?? "未知错误"}。请立即点击“恢复 WinNAT”。";
            if (restored)
            {
                _winNatService.ClearPauseState();
                WinNatPausedByThisApp = false;
            }
            return;
        }

        WinNatStatusMessage = $"已暂停 WinNAT，端口 {targetPort} 当前不再被排除。启动项目后请点击“恢复 WinNAT”。";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "临时释放端口时 WinNAT 流程异常");
            WinNatStatusMessage = $"临时释放端口流程发生异常：{ex.Message}。已保留恢复标记，请检查并点击“恢复 WinNAT”。";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestoreWinNat))]
    private async Task RestoreWinNatAsync()
    {
        if (!WinNatPausedByThisApp && _winNatService.LoadPauseState() is null)
        {
            WinNatStatusMessage = "没有本程序暂停过的 WinNAT 状态。";
            return;
        }
        if (!await _winNatOperationGate.WaitAsync(0))
        {
            WinNatStatusMessage = "WinNAT 操作正在进行，请稍候。";
            return;
        }
        IsWinNatOperationInProgress = true;
        try
        {
            await RestoreWinNatCoreAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "恢复 WinNAT 流程异常");
            WinNatStatusMessage = $"恢复 WinNAT 流程发生异常：{ex.Message}。已保留恢复入口，请重试。";
        }
        finally
        {
            IsWinNatOperationInProgress = false;
            _winNatOperationGate.Release();
        }
    }

    private async Task RestoreWinNatCoreAsync()
    {
        var current = await _winNatService.QueryStatusAsync();
        if (current.State == WinNatServiceState.Running)
        {
            _winNatService.ClearPauseState();
            WinNatPausedByThisApp = false;
            WinNatStatusMessage = "WinNAT 已经处于运行状态，已清除本程序的过期恢复标记。";
            return;
        }
        var result = await _winNatService.StartAsync();
        var running = await _winNatService.QueryStatusAsync();
        if (running.State == WinNatServiceState.Running)
        {
            _winNatService.ClearPauseState();
            WinNatPausedByThisApp = false;
            WinNatStatusMessage = "WinNAT 已恢复。";
        }
        else
        {
            WinNatStatusMessage = $"恢复 WinNAT 失败：{result.Error ?? running.Error ?? "未确认服务已运行"}。请保持程序打开后重试。";
        }
    }

    private async Task CheckWinNatPauseStateAsync()
    {
        var state = _winNatService.LoadPauseState();
        if (state is null) return;
        var status = await _winNatService.QueryStatusAsync();
        if (status.State == WinNatServiceState.Stopped)
        {
            WinNatPausedByThisApp = true;
            WinNatStatusMessage = $"警告：本程序之前暂停了 WinNAT（目标端口 {state.Port}），当前仍处于停止状态。请恢复。";
        }
        else if (status.State == WinNatServiceState.Running)
        {
            _winNatService.ClearPauseState();
        }
        else
        {
            WinNatPausedByThisApp = true;
            WinNatStatusMessage = $"警告：无法确认之前暂停的 WinNAT 状态（目标端口 {state.Port}）。请检查后点击“恢复 WinNAT”。";
        }
    }

    private bool CanStartWinNatOperation() => !IsWinNatOperationInProgress;
    private bool CanRestoreWinNat() => !IsWinNatOperationInProgress;

    [RelayCommand]
    private async Task RemoveExcludedPortRangeAsync(ExcludedPortRangeInfo? range)
    {
        if (range is null) return;
        var portCount = range.NumberOfPorts;
        var confirm = MessageBox.Show(
            $"确定解除完整排除范围 {range.IpFamily}/{range.Protocol} {range.DisplayRange}（共 {portCount} 个端口）吗？\n\n这可能影响 WSL/Docker 及其他依赖此范围的服务。当前操作针对 store=active 生效配置。",
            "确认解除端口排除范围", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        ExcludedPortRangeRemoveResult result;
        try
        {
            result = await _excludedPortRangeService.RemoveAsync(range);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "解除 Windows 排除端口范围失败");
            ExcludedPortStatusMessage = $"解除排除范围失败：{ex.Message}";
            return;
        }
        switch (result.Status)
        {
            case ExcludedPortRangeRemoveStatus.Removed:
                _allExcludedPortRanges.RemoveAll(r => SameExcludedRange(r, range));
                ApplyExcludedPortFilter();
                ExcludedPortStatusMessage = $"已解除范围 {range.DisplayRange}。";
                break;
            case ExcludedPortRangeRemoveStatus.NotFound:
                ExcludedPortStatusMessage = $"目标 {range.IpFamily}/{range.Protocol} {range.DisplayRange} 在操作前核对时已不存在。";
                break;
            case ExcludedPortRangeRemoveStatus.UacCancelled:
                ExcludedPortStatusMessage = $"已取消管理员权限请求，未修改目标 {range.IpFamily}/{range.Protocol} {range.DisplayRange}。";
                break;
            case ExcludedPortRangeRemoveStatus.TimedOut:
                ExcludedPortStatusMessage = $"解除目标 {range.IpFamily}/{range.Protocol} {range.DisplayRange} 超时，未确认范围是否已消失。";
                break;
            default:
                ExcludedPortStatusMessage = $"解除排除范围失败：{result.Error ?? "未知错误"}";
                break;
        }
    }

    private async Task RefreshAsync(RefreshKind kind)
    {
        if (_isDisposed)
        {
            return;
        }

        var refreshCts = new CancellationTokenSource();
        var previousCts = _refreshCts;
        _refreshCts = refreshCts;
        previousCts?.Cancel();
        var token = refreshCts.Token;

        var showOverlay = kind == RefreshKind.Manual;
        ShowRefreshOverlay = showOverlay;
        IsRefreshing = true;
        StatusMessage = kind switch
        {
            RefreshKind.Auto => "正在自动刷新...",
            RefreshKind.Initial => "正在加载...",
            _ => "正在刷新..."
        };

        var overlayStartedAt = showOverlay ? DateTime.UtcNow : default;
        try
        {
            var results = await _portScanner.ScanAsync(token);
            if (!IsCurrentRefresh(refreshCts) || token.IsCancellationRequested)
            {
                return;
            }

            ReplacePortResults(results);

            await RefreshExcludedPortRangesAsync(kind, token, refreshCts);
            if (!IsCurrentRefresh(refreshCts) || token.IsCancellationRequested)
            {
                return;
            }

            LastRefreshTime = DateTime.Now;
            TotalCount = AllPorts.Count;
            ApplyFilter();

            StatusMessage = kind switch
            {
                RefreshKind.Auto => $"自动刷新完成，共 {TotalCount} 条",
                RefreshKind.Initial => $"加载完成，共 {TotalCount} 条",
                _ => $"手动刷新完成，共 {TotalCount} 条"
            };
            Log.Information("{RefreshType}完成，共 {Count} 条连接",
                kind switch
                {
                    RefreshKind.Auto => "自动刷新",
                    RefreshKind.Initial => "初始加载",
                    _ => "手动刷新"
                },
                TotalCount);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentRefresh(refreshCts))
            {
                StatusMessage = "刷新已取消";
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentRefresh(refreshCts))
            {
                return;
            }

            StatusMessage = "刷新失败";
            Log.Error(ex, "刷新端口列表失败");
            if (kind == RefreshKind.Manual)
            {
                MessageBox.Show(
                    $"刷新失败：{ex.Message}",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            var stillCurrent = IsCurrentRefresh(refreshCts);
            if (stillCurrent && showOverlay)
            {
                var remaining = ManualRefreshOverlayMinMs - (int)(DateTime.UtcNow - overlayStartedAt).TotalMilliseconds;
                if (remaining > 0)
                {
                    try
                    {
                        await Task.Delay(remaining, token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }

            if (stillCurrent && IsCurrentRefresh(refreshCts))
            {
                if (showOverlay)
                {
                    ShowRefreshOverlay = false;
                }
                IsRefreshing = false;
            }

            if (ReferenceEquals(_refreshCts, refreshCts))
            {
                _refreshCts = null;
            }
            refreshCts.Dispose();
        }
    }

    private bool IsCurrentRefresh(CancellationTokenSource refreshCts) =>
        !_isDisposed && ReferenceEquals(_refreshCts, refreshCts);

    private const int ManualRefreshOverlayMinMs = 350;
    private static readonly TimeSpan ExcludedPortAutoRefreshInterval = TimeSpan.FromSeconds(15);

    private enum RefreshKind
    {
        Manual,
        Auto,
        Initial
    }

    private bool CanRefresh() => !IsRefreshing;

    [RelayCommand(CanExecute = nameof(CanKillProcess))]
    private async Task KillProcessAsync()
    {
        var targets = GetKillTargets();
        if (targets.Count == 0)
        {
            return;
        }

        KillProcessCommand.NotifyCanExecuteChanged();

        var confirmMessage = targets.Count == 1
            ? $"确定要结束以下进程吗？\n\n进程：{targets[0].ProcessName}\n进程 ID：{targets[0].ProcessId}\n端口：{targets[0].LocalAddress}:{targets[0].LocalPort}\n协议：{targets[0].Protocol}"
            : $"确定要结束以下 {targets.Count} 个进程吗？\n\n{string.Join("\n", targets.Select(t => $"· {t.ProcessName}（PID {t.ProcessId}，{t.LocalAddress}:{t.LocalPort} {t.Protocol}）"))}";

        if (MessageBox.Show(
                confirmMessage,
                "确认结束进程",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var successCount = 0;
        var cancelled = false;
        var failedCount = 0;

        try
        {
            _isKillOperationInProgress = true;
            var batchResult = await _processKillService.KillBatchAsync(targets);
            successCount = batchResult.SuccessCount;
            failedCount = batchResult.FailedCount;
            cancelled = batchResult.Cancelled;

            var killedProcessCount = targets
                .Select(t => t.ProcessId)
                .Distinct()
                .Count(id => !ProcessHelper.IsProcessRunning(id));

            if (killedProcessCount > successCount)
            {
                successCount = killedProcessCount;
            }

            StatusMessage = cancelled
                ? "已取消结束进程"
                : successCount switch
                {
                    0 when failedCount > 0 => "结束进程失败",
                    0 => "结束进程失败",
                    1 => $"已结束进程 {targets[0].ProcessName}（进程 ID {targets[0].ProcessId}）",
                    _ => $"已结束 {successCount} 个进程"
                };

            if (successCount > 0)
            {
                var killedProcessIds = targets.Select(t => t.ProcessId).ToHashSet();
                if (DetailPort is not null && killedProcessIds.Contains(DetailPort.ProcessId))
                {
                    DetailPort = null;
                }

                foreach (var target in targets)
                {
                    target.IsSelected = false;
                    _selectedKeys.Remove(target.SelectionKey);
                }

                UpdateSelectionState();
                StatusMessage = successCount == 1
                    ? $"已结束进程 {targets[0].ProcessName}，正在刷新..."
                    : $"已结束 {successCount} 个进程，正在刷新...";

                await Task.Delay(400);
                await RefreshAsync(RefreshKind.Auto);
            }
        }
        finally
        {
            _isKillOperationInProgress = false;
            KillProcessCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanKillProcess() => !IsRefreshing && GetKillTargets().Count > 0;

    [RelayCommand]
    private void OpenSettings()
    {
        Settings.LoadFromCurrent();
        Settings.SelectedTabIndex = 0;
        CurrentPage = AppPage.Settings;
    }

    [RelayCommand]
    private void NavigateBack()
    {
        Settings.RestoreSavedTheme();
        NavigateToMain();
    }

    private void NavigateToMain() => CurrentPage = AppPage.Main;

    partial void OnDetailPortChanged(PortOccupancyInfo? value)
    {
        _detailPortKey = value?.SelectionKey;
        KillProcessCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsRefreshingChanged(bool value)
    {
        ManualRefreshCommand.NotifyCanExecuteChanged();
        KillProcessCommand.NotifyCanExecuteChanged();
    }

    private void ApplyFilter()
    {
        _portsView.Refresh();
        FilteredCount = _portsView.Cast<object>().Count();
        UpdateSelectionState();

        if (IsRefreshing)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SearchText) && !ShowListenOnly)
        {
            StatusMessage = "就绪";
            return;
        }

        if (FilteredCount > 0)
        {
            StatusMessage = $"找到 {FilteredCount} 条连接。";
            return;
        }

        if (FilteredCount == 0 && (!string.IsNullOrWhiteSpace(SearchText) || ShowListenOnly))
        {
            var excludedMatch = int.TryParse(SearchText.Trim(), out var searchedPort)
                && searchedPort is >= 1 and <= 65535
                && _allExcludedPortRanges.Any(range => range.Contains(searchedPort)
                    && (ProtocolFilter == "全部" || range.Protocol == ProtocolFilter));
            StatusMessage = excludedMatch
                ? "连接列表无匹配；该端口命中下方的 Windows 排除范围。"
                : "连接列表无匹配；请查看下方排除范围或检查其他绑定原因。";
        }
    }

    private async Task RefreshExcludedPortRangesAsync(
        RefreshKind kind, CancellationToken cancellationToken, CancellationTokenSource refreshCts)
    {
        if (!IsCurrentRefresh(refreshCts) || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var force = kind is RefreshKind.Initial or RefreshKind.Manual;
        if (!force && DateTime.UtcNow - _lastExcludedPortReadUtc < ExcludedPortAutoRefreshInterval)
        {
            return;
        }

        _excludedPortRefreshCts?.Cancel();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _excludedPortRefreshCts = linkedCts;
        var token = linkedCts.Token;
        ShowExcludedPortDiagnostics = true;
        if (kind == RefreshKind.Initial || _allExcludedPortRanges.Count == 0)
        {
            ExcludedPortStatusMessage = "正在读取 Windows 当前生效的排除范围...";
        }

        try
        {
            var result = await _excludedPortRangeService.ReadAsync(token);
            if (!IsCurrentRefresh(refreshCts) || !ReferenceEquals(_excludedPortRefreshCts, linkedCts)
                || token.IsCancellationRequested)
            {
                return;
            }

            if (result.Status != ExcludedPortRangeReadStatus.Success)
            {
                ExcludedPortStatusMessage = result.Status == ExcludedPortRangeReadStatus.TimedOut
                    ? "读取排除范围超时，无法确认当前范围。"
                    : $"读取排除范围失败：{result.Error ?? "未知错误"}";
                if (kind == RefreshKind.Initial)
                {
                    _allExcludedPortRanges.Clear();
                    ApplyExcludedPortFilter();
                }
                return;
            }

            _lastExcludedPortReadUtc = DateTime.UtcNow;
            _allExcludedPortRanges.Clear();
            _allExcludedPortRanges.AddRange(result.Ranges);
            ApplyExcludedPortFilter();
            ExcludedPortStatusMessage = $"最近读取 {result.Ranges.Count} 个 Windows 排除范围。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!IsCurrentRefresh(refreshCts) || !ReferenceEquals(_excludedPortRefreshCts, linkedCts)
                || token.IsCancellationRequested)
            {
                return;
            }

            Log.Error(ex, "读取 Windows 排除端口范围失败");
            ExcludedPortStatusMessage = $"读取排除范围失败：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_excludedPortRefreshCts, linkedCts))
            {
                _excludedPortRefreshCts = null;
            }
            linkedCts.Dispose();
        }
    }

    private void ApplyExcludedPortFilter()
    {
        var port = int.TryParse(SearchText.Trim(), out var parsedPort) && parsedPort is >= 1 and <= 65535
            ? parsedPort
            : (int?)null;
        ExcludedPortRanges.Clear();
        foreach (var range in _allExcludedPortRanges)
        {
            if ((port is null || range.Contains(port.Value))
                && (ProtocolFilter == "全部" || range.Protocol == ProtocolFilter))
            {
                ExcludedPortRanges.Add(range);
            }
        }
    }

    private static bool SameExcludedRange(ExcludedPortRangeInfo left, ExcludedPortRangeInfo right) =>
        left.Protocol == right.Protocol && left.IpFamily == right.IpFamily
        && left.StartPort == right.StartPort && left.NumberOfPorts == right.NumberOfPorts;

    private void ReplacePortResults(IReadOnlyList<PortOccupancyInfo> results)
    {
        foreach (var port in AllPorts)
        {
            port.PropertyChanged -= OnPortPropertyChanged;
            if (port.IsSelected)
            {
                _selectedKeys.Add(port.SelectionKey);
            }
        }

        AllPorts.Clear();
        foreach (var item in results)
        {
            item.IsSelected = _selectedKeys.Contains(item.SelectionKey);
            item.PropertyChanged += OnPortPropertyChanged;
            AllPorts.Add(item);
        }

        DetailPort = _detailPortKey is null
            ? null
            : AllPorts.FirstOrDefault(p => p.SelectionKey == _detailPortKey);

        UpdateSelectionState();
    }

    private void OnPortPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PortOccupancyInfo port || e.PropertyName != nameof(PortOccupancyInfo.IsSelected))
        {
            return;
        }

        if (port.IsSelected)
        {
            _selectedKeys.Add(port.SelectionKey);
        }
        else
        {
            _selectedKeys.Remove(port.SelectionKey);
        }

        if (_isBulkSelectionUpdate)
        {
            return;
        }

        UpdateSelectionState();
    }

    private void SetFilteredSelection(bool selected)
    {
        _isBulkSelectionUpdate = true;
        try
        {
            foreach (var port in _portsView.Cast<PortOccupancyInfo>())
            {
                port.IsSelected = selected;
            }
        }
        finally
        {
            _isBulkSelectionUpdate = false;
            UpdateSelectionState();
        }
    }

    private void UpdateSelectionState()
    {
        SelectedCount = AllPorts.Count(p => p.IsSelected);

        _suppressSelectAllUpdate = true;
        try
        {
            var visible = _portsView.Cast<PortOccupancyInfo>().ToList();
            if (visible.Count == 0)
            {
                IsAllFilteredSelected = false;
            }
            else
            {
                var selectedVisible = visible.Count(p => p.IsSelected);
                IsAllFilteredSelected = selectedVisible switch
                {
                    0 => false,
                    var count when count == visible.Count => true,
                    _ => null
                };
            }
        }
        finally
        {
            _suppressSelectAllUpdate = false;
        }

        KillProcessCommand.NotifyCanExecuteChanged();
    }

    private List<PortOccupancyInfo> GetKillTargets()
    {
        var checkedTargets = AllPorts
            .Where(p => p.IsSelected && p.CanKillProcess)
            .GroupBy(p => p.ProcessId)
            .Select(g => g.First())
            .ToList();

        if (checkedTargets.Count > 0)
        {
            return checkedTargets;
        }

        if (DetailPort?.CanKillProcess == true)
        {
            return [DetailPort];
        }

        return [];
    }

    private bool FilterPort(object item)
    {
        if (item is not PortOccupancyInfo port)
        {
            return false;
        }

        if (ShowListenOnly && port.State is not ("监听" or "Docker 映射" or "-"))
        {
            return false;
        }

        if (!string.Equals(ProtocolFilter, "全部", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(port.Protocol, ProtocolFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
        {
            return true;
        }

        var keyword = SearchText.Trim();

        if (int.TryParse(keyword, out var portNumber))
        {
            return port.LocalPort == portNumber || port.RemotePort == portNumber;
        }

        return port.ProcessName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || port.ProcessId.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || port.LocalAddress.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || port.RemoteAddress.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || port.ProcessPath.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || port.ContainerName.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyRefreshSettings()
    {
        var settings = _settingsService.Current;
        _isApplyingRefreshSettings = true;
        try
        {
            AutoRefreshEnabled = settings.AutoRefreshEnabled;
        }
        finally
        {
            _isApplyingRefreshSettings = false;
        }

        _autoRefreshTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(settings.AutoRefreshIntervalSeconds, 2, 300));
        if (AutoRefreshEnabled)
        {
            _autoRefreshTimer.Start();
        }
        else
        {
            _autoRefreshTimer.Stop();
        }
    }

    private void PersistRefreshSettings()
    {
        var settings = _settingsService.Current;
        settings.AutoRefreshEnabled = AutoRefreshEnabled;
        _settingsService.Save(settings);
    }

    public void Dispose()
    {
        _isDisposed = true;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= OnAutoRefreshTimerTick;

        var refreshCts = _refreshCts;
        _refreshCts = null;
        refreshCts?.Cancel();

        var excludedPortRefreshCts = _excludedPortRefreshCts;
        _excludedPortRefreshCts = null;
        excludedPortRefreshCts?.Cancel();
    }
}
