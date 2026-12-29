using System.Globalization;
using PortMonitor.Services;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;

internal static class DailyLogTests
{
    private const string Template = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";
    public static void Run()
    {
        var original = AppContext.BaseDirectory;
        var root = Path.Combine(Path.GetTempPath(), "PortMonitor-DailyLogTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", root);
            TestIndependentSinksAppend(root);
            LoggingService.Initialize();
            TestRoutingFormattingAppendAndRelease(root);
            TestConcurrentWritesAndDisposeRelease(root);
            Console.WriteLine("Daily log tests passed.");
        }
        finally
        {
            Log.CloseAndFlush();
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", original);
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }
    private static void TestIndependentSinksAppend(string root)
    {
        var logDir = Path.Combine(root, "multi");
        var time = Local(2024, 12, 31, 23, 59, 59);
        using (var first = new DailyFileSink(logDir, Template))
        using (var second = new DailyFileSink(logDir, Template))
        {
            second.Emit(Event(time, LogEventLevel.Information, "B1"));
            first.Emit(Event(time, LogEventLevel.Information, "A1"));
            second.Emit(Event(time, LogEventLevel.Information, "B2"));
            first.Emit(Event(time, LogEventLevel.Information, "A2"));
        }
        var lines = ReadSharedLines(LogFile(logDir, time));
        Check(lines.Length == 4 && new[] { "A1", "A2", "B1", "B2" }.All(m => lines.Any(l => l.Contains(m))), "两个独立接收器交错写入同一文件发生覆盖");
    }
    private static void TestRoutingFormattingAppendAndRelease(string root)
    {
        var start = Local(2023, 12, 31, 23, 59, 59, 123);
        var nextYear = Local(2024, 1, 1, 0, 0, 0, 1);
        var leapDay = Local(2024, 2, 29, 12, 34, 56, 789);
        var exception = new InvalidOperationException("模拟异常");
        Log.Write(Event(start, LogEventLevel.Information, "跨年 {Marker}", properties: [("Marker", "Y2023")]));
        Log.Write(Event(nextYear, LogEventLevel.Error, "失败 {Code}", exception, ("Code", 42)));
        Log.Write(Event(leapDay, LogEventLevel.Warning, "闰日 {Marker}", properties: [("Marker", "LEAP")]));
        Log.Write(Event(start, LogEventLevel.Information, "追加 {Marker}", properties: [("Marker", "APPEND")]));
        Log.Information("直接信息 {Marker}", "DIRECT-INF");
        Log.Error(exception, "直接错误 {Marker}", "DIRECT-ERR");
        LoggingService.Write(LogEventLevel.Warning, "包装写入 {Marker}", "DIRECT-WRN");
        Log.Debug("不应写入 {Marker}", "DIRECT-DBG");
        var logDir = Path.Combine(root, "log");
        var fileLeap = LogFile(logDir, leapDay);
        var fileToday = LogFile(logDir, DateTime.Now);
        foreach (var file in new[] { LogFile(logDir, start), LogFile(logDir, nextYear), fileLeap, fileToday }) Check(File.Exists(file), $"缺少日志文件：{file}");
        Check(ReadShared(LogFile(logDir, start)).Contains("2023-12-31 23:59:59.123 [INF] 跨年 Y2023")
            && ReadShared(LogFile(logDir, start)).Contains("追加 APPEND"), "跨年路由或追加内容错误");
        Check(ReadShared(LogFile(logDir, nextYear)).Contains("2024-01-01 00:00:00.001 [ERR] 失败 42")
            && ReadShared(LogFile(logDir, nextYear)).Contains("System.InvalidOperationException: 模拟异常"), "跨年异常或级别错误");
        Check(ReadShared(fileLeap).Contains("2024-02-29 12:34:56.789 [WRN] 闰日 LEAP"), "闰日级别或格式错误");
        var contentToday = ReadShared(fileToday);
        Check(contentToday.Contains("[INF] 直接信息 DIRECT-INF") && contentToday.Contains("[ERR] 直接错误 DIRECT-ERR")
            && contentToday.Contains("[WRN] 包装写入 DIRECT-WRN") && !contentToday.Contains("DIRECT-DBG"),
            "直接调用格式、级别或过滤错误");
        using (File.Open(fileLeap, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }
    private static void TestConcurrentWritesAndDisposeRelease(string root)
    {
        var logDir = Path.Combine(root, "log");
        var dates = new[] { Local(2021, 12, 31, 23, 59, 59), Local(2022, 1, 1), Local(2022, 2, 1) };
        Parallel.For(0, 240, i => Log.Write(Event(dates[i % 3].AddMilliseconds(i), LogEventLevel.Information,
            "并发 {Marker}", properties: [("Marker", $"C-{i:D3}")])));
        foreach (var date in dates)
        {
            var lines = ReadSharedLines(LogFile(logDir, date));
            Check(lines.Length == 80 && lines.Distinct().Count() == 80 && lines.All(l => l.Contains("[INF] 并发 C-")), $"并发写入数量或格式错误：{lines.Length} 行");
        }
        LoggingService.Shutdown();
        var today = LogFile(logDir, DateTime.Now);
        Check(ReadShared(today).Contains("端口监控 退出"), "退出日志缺失");
        foreach (var file in dates.Select(date => LogFile(logDir, date)).Append(today))
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }
    private static LogEvent Event(DateTime local, LogEventLevel level, string template, Exception? exception = null,
        params (string Name, object? Value)[] properties)
        => new(new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)), level, exception,
            new MessageTemplateParser().Parse(template),
            properties.Select(p => new LogEventProperty(p.Name, new ScalarValue(p.Value))).ToArray());
    private static DateTime Local(int y, int m, int d, int h = 0, int mi = 0, int s = 0, int ms = 0)
        => new(y, m, d, h, mi, s, ms, DateTimeKind.Local);
    private static string LogFile(string logDirectory, DateTime date) => Path.Combine(logDirectory,
        date.ToString("yyyy", CultureInfo.InvariantCulture), date.ToString("MM", CultureInfo.InvariantCulture),
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    private static string[] ReadSharedLines(string path) => ReadShared(path).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException("日志测试失败：" + message); }
}
