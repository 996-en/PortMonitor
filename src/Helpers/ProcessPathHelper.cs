using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PortMonitor.Helpers;

/// <summary>
/// 尝试获取进程可执行文件路径，MainModule 失败时回退 QueryFullProcessImageName。
/// </summary>
internal static class ProcessPathHelper
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    internal static string TryGetProcessPath(Process process)
    {
        try
        {
            var path = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }
        catch
        {
            // 权限不足时 MainModule 可能失败，继续尝试 API 回退。
        }

        try
        {
            const int maxPath = 32768;
            var buffer = new StringBuilder(maxPath);
            var size = maxPath;
            if (QueryFullProcessImageName(process.Handle, 0, buffer, ref size))
            {
                return buffer.ToString();
            }
        }
        catch
        {
            // 忽略，由调用方展示占位文案。
        }

        return string.Empty;
    }
}
