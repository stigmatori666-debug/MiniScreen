using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

public sealed class CpuSensor : ISensor
{
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private long _idle, _total;

    public void Read(IDictionary<string, object> data)
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return;
        var total = kernel + user; // kernel уже включает idle
        if (_total != 0 && total > _total)
            data["cpu.load"] = 100f * (1 - (float)(idle - _idle) / (total - _total));
        (_idle, _total) = (idle, total);
    }
}

public sealed class MemorySensor : ISensor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    public void Read(IDictionary<string, object> data)
    {
        var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref s)) return;
        const float gb = 1024f * 1024 * 1024;
        data["ram.load"] = (float)s.Load;
        data["ram.used"] = (s.TotalPhys - s.AvailPhys) / gb;
        data["ram.total"] = s.TotalPhys / gb;
    }
}

public sealed class NetworkSensor : ISensor
{
    private long _received, _sent;
    private DateTime _at;

    public void Read(IDictionary<string, object> data)
    {
        var stats = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        n.GetIPProperties().GatewayAddresses.Count > 0)
            .Select(n => n.GetIPStatistics()).ToList();
        var received = stats.Sum(s => s.BytesReceived);
        var sent = stats.Sum(s => s.BytesSent);
        var now = DateTime.UtcNow;
        if (_at != default)
        {
            var seconds = (float)(now - _at).TotalSeconds;
            data["net.down"] = Math.Max(0, received - _received) / seconds / 1024 / 1024;
            data["net.up"] = Math.Max(0, sent - _sent) / seconds / 1024 / 1024;
        }
        (_received, _sent, _at) = (received, sent, now);
    }
}
