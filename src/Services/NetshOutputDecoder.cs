using System.Globalization;
using System.Text;

namespace PortMonitor.Services;

/// <summary>按 netsh 实际输出解码命令输出，避免把 UTF-8 中文错误当成系统代码页。</summary>
internal static class NetshOutputDecoder
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding SystemFallback = CreateSystemFallback();

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        try
        {
            return Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return SystemFallback.GetString(bytes);
        }
    }

    private static Encoding CreateSystemFallback()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (ArgumentException)
        {
            return Encoding.Default;
        }
    }
}
