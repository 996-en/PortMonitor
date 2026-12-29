using System.Globalization;
using System.IO;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace PortMonitor.Services;

/// <summary>
/// 日志服务，按事件本地日期写入安装目录下 log/yyyy/MM/yyyy-MM-dd.log。
/// </summary>
public static class LoggingService
{
    private const string OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    private static readonly object SyncRoot = new();
    private static DailyFileSink? _sink;

    /// <summary>
    /// 初始化 Serilog，并记录应用启动日志。
    /// </summary>
    public static void Initialize()
    {
        lock (SyncRoot)
        {
            Log.CloseAndFlush();

            var sink = CreateSink();
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.Sink(sink)
                .CreateLogger();
            _sink = sink;
        }

        Log.Information("端口监控 启动，版本 {Version}", typeof(App).Assembly.GetName().Version?.ToString() ?? "1.0.0");
    }

    /// <summary>
    /// 刷新并关闭日志，记录应用退出日志。
    /// </summary>
    public static void Shutdown()
    {
        lock (SyncRoot)
        {
            Log.Information("端口监控 退出");
            Log.CloseAndFlush();
            _sink = null;
        }
    }

    /// <summary>
    /// 写入指定级别日志，由日志接收器按事件本地日期自动切换文件。
    /// </summary>
    public static void Write(LogEventLevel level, string message, params object[] args)
    {
        EnsureConfigured();
        Log.Write(level, message, args);
    }

    private static void EnsureConfigured()
    {
        if (Volatile.Read(ref _sink) is not null)
        {
            return;
        }

        lock (SyncRoot)
        {
            if (_sink is not null)
            {
                return;
            }

            var sink = CreateSink();
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.Sink(sink)
                .CreateLogger();
            _sink = sink;
        }
    }

    private static DailyFileSink CreateSink()
    {
        return new DailyFileSink(Path.Combine(AppContext.BaseDirectory, "log"), OutputTemplate);
    }
}

/// <summary>
/// 按事件本地日期持有对应的 Serilog 文件日志器，换日和释放时关闭旧文件句柄。
/// </summary>
internal sealed class DailyFileSink : ILogEventSink, IDisposable
{
    private readonly string _logDirectory;
    private readonly string _outputTemplate;
    private readonly object _syncRoot = new();
    private Logger? _logger;
    private string? _currentDateKey;
    private bool _disposed;

    public DailyFileSink(string logDirectory, string outputTemplate)
    {
        _logDirectory = logDirectory;
        _outputTemplate = outputTemplate;
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            var localTime = logEvent.Timestamp.LocalDateTime;
            var dateKey = localTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!string.Equals(_currentDateKey, dateKey, StringComparison.Ordinal))
            {
                Rotate(localTime, dateKey);
            }

            _logger!.Write(logEvent);
        }
    }

    private void Rotate(DateTime localTime, string dateKey)
    {
        var previous = _logger;
        _logger = null;
        _currentDateKey = null;
        previous?.Dispose();

        var filePath = Path.Combine(
            _logDirectory,
            localTime.ToString("yyyy", CultureInfo.InvariantCulture),
            localTime.ToString("MM", CultureInfo.InvariantCulture),
            dateKey + ".log");
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        _logger = new LoggerConfiguration()
            .WriteTo.File(
                filePath,
                shared: true,
                rollingInterval: RollingInterval.Infinite,
                outputTemplate: _outputTemplate)
            .CreateLogger();
        _currentDateKey = dateKey;
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _currentDateKey = null;
            var logger = _logger;
            _logger = null;
            logger?.Dispose();
        }
    }
}
