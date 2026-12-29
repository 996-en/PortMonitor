using System.Net;
using System.Runtime.InteropServices;

namespace PortMonitor.Native;

/// <summary>
/// Windows IP Helper API 封装，用于枚举 TCP/UDP 连接及占用进程 PID。
/// </summary>
internal static class IpHelperNative
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int dwOutBufLen,
        bool sort,
        int ipVersion,
        int tblClass,
        uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable,
        ref int dwOutBufLen,
        bool sort,
        int ipVersion,
        int tblClass,
        uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;

        public uint LocalScopeId;
        public uint LocalPort;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;

        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdpRowOwnerPid
    {
        public uint LocalAddr;
        public uint LocalPort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;

        public uint LocalScopeId;
        public uint LocalPort;
        public uint OwningPid;
    }

    internal static IReadOnlyList<RawPortEntry> GetAllEntries()
    {
        var entries = new List<RawPortEntry>();
        entries.AddRange(ReadTcpTable(AfInet, false));
        entries.AddRange(ReadTcpTable(AfInet6, true));
        entries.AddRange(ReadUdpTable(AfInet, false));
        entries.AddRange(ReadUdpTable(AfInet6, true));
        return entries;
    }

    private static IEnumerable<RawPortEntry> ReadTcpTable(int addressFamily, bool isIpv6)
    {
        if (!TryQueryTable(isIpv6, addressFamily, true, out var buffer, out var bufferSize))
        {
            yield break;
        }

        try
        {
            var rowCount = Marshal.ReadInt32(buffer);
            var rowSize = isIpv6 ? Marshal.SizeOf<MibTcp6RowOwnerPid>() : Marshal.SizeOf<MibTcpRowOwnerPid>();
            var rowPtr = buffer + sizeof(int);

            for (var i = 0; i < rowCount; i++)
            {
                if (isIpv6)
                {
                    var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr);
                    yield return new RawPortEntry(
                        "TCP",
                        FormatIpv6(row.LocalAddr),
                        PortFromNetworkOrder(row.LocalPort),
                        FormatIpv6(row.RemoteAddr),
                        PortFromNetworkOrder(row.RemotePort),
                        MapTcpState(row.State),
                        (int)row.OwningPid);
                }
                else
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr);
                    yield return new RawPortEntry(
                        "TCP",
                        FormatIpv4(row.LocalAddr),
                        PortFromNetworkOrder(row.LocalPort),
                        FormatIpv4(row.RemoteAddr),
                        PortFromNetworkOrder(row.RemotePort),
                        MapTcpState(row.State),
                        (int)row.OwningPid);
                }

                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IEnumerable<RawPortEntry> ReadUdpTable(int addressFamily, bool isIpv6)
    {
        if (!TryQueryTable(isIpv6, addressFamily, false, out var buffer, out _))
        {
            yield break;
        }

        try
        {
            var rowCount = Marshal.ReadInt32(buffer);
            var rowSize = isIpv6 ? Marshal.SizeOf<MibUdp6RowOwnerPid>() : Marshal.SizeOf<MibUdpRowOwnerPid>();
            var rowPtr = buffer + sizeof(int);

            for (var i = 0; i < rowCount; i++)
            {
                if (isIpv6)
                {
                    var row = Marshal.PtrToStructure<MibUdp6RowOwnerPid>(rowPtr);
                    yield return new RawPortEntry(
                        "UDP",
                        FormatIpv6(row.LocalAddr),
                        PortFromNetworkOrder(row.LocalPort),
                        "*",
                        0,
                        "-",
                        (int)row.OwningPid);
                }
                else
                {
                    var row = Marshal.PtrToStructure<MibUdpRowOwnerPid>(rowPtr);
                    yield return new RawPortEntry(
                        "UDP",
                        FormatIpv4(row.LocalAddr),
                        PortFromNetworkOrder(row.LocalPort),
                        "*",
                        0,
                        "-",
                        (int)row.OwningPid);
                }

                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TryQueryTable(bool isIpv6, int addressFamily, bool isTcp, out IntPtr buffer, out int bufferSize)
    {
        buffer = IntPtr.Zero;
        bufferSize = 0;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
            }

            if (bufferSize < 8192)
            {
                bufferSize = 8192;
            }

            buffer = Marshal.AllocHGlobal(bufferSize);
            var size = bufferSize;
            var result = isTcp
                ? GetExtendedTcpTable(buffer, ref size, true, addressFamily, TcpTableOwnerPidAll, 0)
                : GetExtendedUdpTable(buffer, ref size, true, addressFamily, UdpTableOwnerPid, 0);

            if (result == 0)
            {
                bufferSize = size;
                return true;
            }

            if (result == ErrorInsufficientBuffer)
            {
                bufferSize = size;
                continue;
            }

            Marshal.FreeHGlobal(buffer);
            buffer = IntPtr.Zero;
            return false;
        }

        if (buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(buffer);
            buffer = IntPtr.Zero;
        }

        return false;
    }

    internal static int PortFromNetworkOrder(uint port) =>
        (int)(((port >> 8) & 0xFF) | ((port & 0xFF) << 8));

    private static string FormatIpv4(uint address) =>
        $"{address & 0xFF}.{(address >> 8) & 0xFF}.{(address >> 16) & 0xFF}.{(address >> 24) & 0xFF}";

    private static string FormatIpv6(byte[] address) =>
        new IPAddress(address).ToString();

    private static string MapTcpState(uint state) => state switch
    {
        1 => "已关闭",
        2 => "监听",
        3 => "同步发送",
        4 => "同步接收",
        5 => "已建立",
        6 => "终止等待1",
        7 => "终止等待2",
        8 => "关闭等待",
        9 => "正在关闭",
        10 => "最后确认",
        11 => "时间等待",
        12 => "删除连接",
        _ => $"未知({state})"
    };

    internal readonly record struct RawPortEntry(
        string Protocol,
        string LocalAddress,
        int LocalPort,
        string RemoteAddress,
        int RemotePort,
        string State,
        int ProcessId);
}
