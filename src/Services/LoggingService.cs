using System.IO;
using Serilog;
using Serilog.Events;

namespace PortMonitor.Services;

/// <summary>
/// 日志服务，按 年/月/日 写入安装目录下的 log 文件夹。
/// </summary>
public static class LoggingService
{
    private static string? _currentDateKey;
    private static readonly object SyncRoot = new();

    /// <summary>
    /// 初始化 Serilog，并记录应用启动日志。
    /// </summary>
    public static void Initialize()
    {
        EnsureLogger(DateTime.Now);
        Log.Information("端口监控 启动，版本 {Version}", typeof(App).Assembly.GetName().Version?.ToString() ?? "1.0.0");
    }

    /// <summary>
    /// 刷新并关闭日志，记录应用退出日志。
    /// </summary>
    public static void Shutdown()
    {
        Log.Information("端口监控 退出");
        Log.CloseAndFlush();
    }

    /// <summary>
    /// 写入指定级别日志，跨天时自动切换日志文件。
    /// </summary>
    public static void Write(LogEventLevel level, string message, params object[] args)
    {
        EnsureLogger(DateTime.Now);
        Log.Write(level, message, args);
    }

    /// <summary>
    /// 确保当前日期的日志文件已创建并配置好。
    /// </summary>
    private static void EnsureLogger(DateTime timestamp)
    {
        var dateKey = timestamp.ToString("yyyy-MM-dd");
        if (string.Equals(_currentDateKey, dateKey, StringComparison.Ordinal))
        {
            return;
        }

        lock (SyncRoot)
        {
            if (string.Equals(_currentDateKey, dateKey, StringComparison.Ordinal))
            {
                return;
            }

            Log.CloseAndFlush();

            var logDirectory = Path.Combine(
                AppContext.BaseDirectory,
                "log",
                timestamp.ToString("yyyy"),
                timestamp.ToString("MM"));

            Directory.CreateDirectory(logDirectory);

            var logFilePath = Path.Combine(logDirectory, $"{dateKey}.log");

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    logFilePath,
                    rollingInterval: RollingInterval.Infinite,
                    shared: true,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            _currentDateKey = dateKey;
        }
    }
}
