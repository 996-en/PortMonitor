using PortMonitor.Services;
using System.Reflection;
using System.Text;

if (args.Length > 0 && args[0] == "--fake-docker")
{
    DockerScanTests.RunFakeDocker(args);
    return;
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var english = """
Protocol tcp Port Exclusion Ranges
Start Port    End Port
----------    --------
      1033        1132
     50000       50059     *
""";
var parsedEnglish = ExcludedPortRangeService.ParseRanges(english, "TCP", "ipv4");
Assert(parsedEnglish.Count == 2, "英文标题解析数量错误");
Assert(parsedEnglish[0].StartPort == 1033 && parsedEnglish[0].NumberOfPorts == 100, "范围长度解析错误");
Assert(parsedEnglish[1].IsAdministratorExcluded, "管理员 * 标记未保留");
Assert(parsedEnglish[1].Contains(50059) && !parsedEnglish[1].Contains(50060), "范围边界判断错误");

var chinese = """
协议 tcp 端口排除范围
起始端口    结束端口
----------  --------
      4000        4000
""";
var parsedChinese = ExcludedPortRangeService.ParseRanges(chinese, "UDP", "ipv6");
Assert(parsedChinese.Count == 1 && parsedChinese[0].StartPort == 4000, "中文标题解析失败");
Assert(ExcludedPortRangeService.ParseRanges(string.Empty, "TCP", "ipv4").Count == 0, "空输出应为空");
Assert(ExcludedPortRangeService.ParseRanges("99999 100000\n1 0", "TCP", "ipv4").Count == 0, "非法范围未被丢弃");
var releaseRange = new PortMonitor.Models.ExcludedPortRangeInfo
{
    Protocol = "TCP", IpFamily = "ipv4", StartPort = 8000, NumberOfPorts = 100
};
Assert(WinNatReleaseRules.TryGetTargetPort("8080", releaseRange, out var target) && target == 8080,
    "范围内数字端口未被接受");
Assert(!WinNatReleaseRules.TryGetTargetPort("8081 extra", releaseRange, out _),
    "非单个数字搜索内容不应被接受");
Assert(!WinNatReleaseRules.TryGetTargetPort("7999", releaseRange, out _),
    "范围外端口不应被接受");

var utf8Error = Encoding.UTF8.GetBytes("拒绝访问。\r\n");
Assert(DecodeNetshOutput(utf8Error).Contains("拒绝访问。"), "UTF-8 中文错误解码失败");

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var oemEncoding = Encoding.GetEncoding(936);
var oemError = oemEncoding.GetBytes("拒绝访问。\r\n");
Assert(DecodeNetshOutput(oemError).Contains("拒绝访问。"), "OEM/GBK 中文错误回退解码失败");

Console.WriteLine("ExcludedPortRange parser tests passed.");

SelectionBatchTests.Run();
RefreshSettingsTests.Run();
DailyLogTests.Run();
await DockerScanTests.RunAsync();
await ParallelRangeTests.RunAsync();

if (args.Contains("--live"))
{
    var live = await new ExcludedPortRangeService().ReadAsync();
    Assert(live.Status == ExcludedPortRangeReadStatus.Success,
        $"读取本机排除范围失败：{live.Error}");
    Console.WriteLine($"Live excluded port ranges read: {live.Ranges.Count}.");

    var winNat = await new WinNatService().QueryStatusAsync();
    Assert(winNat.State != WinNatServiceState.Unknown,
        $"读取 WinNAT 状态失败：{winNat.Error}");
    Console.WriteLine($"Live WinNAT state: {winNat.State}.");
}

static string DecodeNetshOutput(byte[] bytes)
{
    var decoder = typeof(ExcludedPortRangeService).Assembly
        .GetType("PortMonitor.Services.NetshOutputDecoder")
        ?? throw new InvalidOperationException("找不到 netsh 输出解码器");
    var method = decoder.GetMethod("Decode", BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException("找不到 netsh 输出解码方法");
    return (string)(method.Invoke(null, [bytes])
        ?? throw new InvalidOperationException("netsh 输出解码结果为空"));
}
