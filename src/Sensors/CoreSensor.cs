using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>Загрузка каждого логического ядра ("core.0", "core.1", …) и сколько из них занято.</summary>
public sealed class CoreSensor : ISensor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Performance
    {
        public long Idle, Kernel, User, Dpc, Interrupt;
        public uint InterruptCount;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, [Out] Performance[] info, int length, out int returned);

    /// <summary>Ядро считается занятым, если загружено сильнее этого.</summary>
    private const float Busy = 10;

    private Performance[]? _last;

    public void Read(IDictionary<string, object> data)
    {
        var now = new Performance[Math.Min(Environment.ProcessorCount, 64)];
        if (NtQuerySystemInformation(8, now, now.Length * Marshal.SizeOf<Performance>(), out _) != 0) return;
        data["core.count"] = (float)now.Length;
        if (_last is { } last && last.Length == now.Length)
        {
            var busy = 0;
            for (var i = 0; i < now.Length; i++)
            {
                var total = now[i].Kernel + now[i].User - last[i].Kernel - last[i].User;
                var load = total > 0 ? Math.Clamp(100f * (1 - (float)(now[i].Idle - last[i].Idle) / total), 0, 100) : 0;
                data[$"core.{i}"] = load;
                if (load > Busy) busy++;
            }
            data["core.busy"] = (float)busy;
        }
        _last = now;
    }
}

/// <summary>Системный диск и время работы компьютера.</summary>
public sealed class SystemInfoSensor : ISensor
{
    public void Read(IDictionary<string, object> data)
    {
        const float gb = 1024f * 1024 * 1024;
        var disk = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        data["disk.free"] = disk.AvailableFreeSpace / gb;
        data["disk.load"] = 100f * (1 - (float)disk.AvailableFreeSpace / disk.TotalSize);
        data["uptime"] = (float)(Environment.TickCount64 / 1000.0);
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            data[$"disk.{drive.Name[0]}.free"] = drive.AvailableFreeSpace / gb;
        }
    }
}
