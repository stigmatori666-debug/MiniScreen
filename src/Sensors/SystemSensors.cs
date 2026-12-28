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

/// <summary>Название процессора из реестра Windows.</summary>
public sealed class CpuNameSensor : ISensor
{
    private readonly string _name = Short(Microsoft.Win32.Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "");

    /// <summary>«Intel(R) Core(TM) i5-14600KF» → «Core i5-14600KF».</summary>
    public static string Short(string full)
    {
        var name = full.Replace("(R)", "").Replace("(TM)", "").Replace("Intel ", "").Replace("AMD ", "").Replace(" Processor", "");
        var cut = name.IndexOf(" CPU", StringComparison.Ordinal);
        if (cut < 0) cut = name.IndexOf('@');
        if (cut > 0) name = name[..cut];
        cut = name.IndexOf("-Core", StringComparison.Ordinal); // «Ryzen 7 7800X3D 8-Core»
        if (cut > 0) name = name[..name.LastIndexOf(' ', cut)];
        return name.Trim();
    }

    // Базовая частота из паспорта процессора: всё, что выше, это буст.
    private readonly float _base = Microsoft.Win32.Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null) is int mhz ? mhz : 0;

    public void Read(IDictionary<string, object> data)
    {
        if (_name.Length > 0) data["cpu.name"] = _name;
        if (_base > 0) data["cpu.base"] = _base;
    }
}

public sealed class MemorySensor : ISensor
{
    private readonly int _clock = ReadClock();

    [DllImport("kernel32.dll")] private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);

    /// <summary>Настоящая частота памяти (МТ/с) из таблицы SMBIOS, запись 17 «планка памяти».</summary>
    private static int ReadClock()
    {
        const uint smbios = 0x52534D42; // 'RSMB'
        var size = GetSystemFirmwareTable(smbios, 0, null, 0);
        if (size < 8) return 0;
        var data = new byte[size];
        if (GetSystemFirmwareTable(smbios, 0, data, size) != size) return 0;
        for (var at = 8; at + 4 < data.Length;)
        {
            int type = data[at], length = data[at + 1];
            if (length < 4 || type == 127) break;
            // Смещение 0x20: настроенная частота; пустой разъём даёт 0.
            if (type == 17 && length >= 0x22 && at + 0x22 <= data.Length)
            {
                var speed = data[at + 0x20] | data[at + 0x21] << 8;
                if (speed is > 0 and < 0xFFFF) return speed;
            }
            var next = at + length; // дальше строки записи, они кончаются двумя нулями
            while (next + 1 < data.Length && (data[next] != 0 || data[next + 1] != 0)) next++;
            at = next + 2;
        }
        return 0;
    }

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
        if (_clock > 0) data["ram.clock"] = (float)_clock;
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
