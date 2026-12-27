using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>
/// Видеокарта NVIDIA через nvml.dll из драйвера (без прав администратора).
/// Прямой вызов почти бесплатный, в отличие от запуска nvidia-smi каждую секунду.
/// </summary>
public sealed class NvidiaSensor : ISensor
{
    private const string Library = "nvml.dll";

    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong Total, Free, Used; }

    [DllImport(Library)] private static extern int nvmlInit_v2();
    [DllImport(Library)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Library)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization value);
    [DllImport(Library)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport(Library)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory value);
    [DllImport(Library)] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int kind, out uint megahertz);
    [DllImport(Library)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Library)] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);

    private IntPtr _device;
    private bool _missing;

    public void Read(IDictionary<string, object> data)
    {
        if (_missing || !Open()) return;
        const float gb = 1024f * 1024 * 1024;
        var failed = 0;
        bool Ok(int code) { if (code != 0) failed++; return code == 0; }

        if (Ok(nvmlDeviceGetUtilizationRates(_device, out var load))) data["gpu.load"] = (float)load.Gpu;
        if (Ok(nvmlDeviceGetTemperature(_device, 0, out var temp))) data["gpu.temp"] = (float)temp;
        if (Ok(nvmlDeviceGetMemoryInfo(_device, out var memory)))
        {
            data["gpu.vram.used"] = memory.Used / gb;
            data["gpu.vram.total"] = memory.Total / gb;
        }
        if (Ok(nvmlDeviceGetClockInfo(_device, 0, out var clock))) data["gpu.clock"] = (float)clock;
        if (Ok(nvmlDeviceGetClockInfo(_device, 2, out var memoryClock))) data["gpu.memclock"] = (float)memoryClock;
        if (Ok(nvmlDeviceGetPowerUsage(_device, out var power))) data["gpu.power"] = power / 1000f;
        if (Ok(nvmlDeviceGetFanSpeed(_device, out var fan))) data["gpu.fan"] = (float)fan;
        // Драйвер обновили или перезапустили: в следующий раз открываем заново.
        if (failed >= 3) _device = IntPtr.Zero;
    }

    private bool Open()
    {
        if (_device != IntPtr.Zero) return true;
        try { return nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _device) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _missing = true; // не NVIDIA
            return false;
        }
    }
}
