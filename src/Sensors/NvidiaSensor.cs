using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>Видеокарта NVIDIA через nvidia-smi из драйвера (без прав администратора).</summary>
public sealed class NvidiaSensor : ISensor
{
    private static readonly string[] Keys =
        { "gpu.load", "gpu.temp", "gpu.vram.used", "gpu.vram.total", "gpu.power", "gpu.fan" };

    public void Read(IDictionary<string, object> data)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = System.IO.Path.Combine(System.Environment.SystemDirectory, "nvidia-smi.exe"),
            Arguments = "--query-gpu=utilization.gpu,temperature.gpu,memory.used,memory.total,power.draw,fan.speed --format=csv,noheader,nounits",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var line = process.StandardOutput.ReadLine();
        if (!process.WaitForExit(2000)) { process.Kill(); return; }
        var parts = line?.Split(',') ?? System.Array.Empty<string>();
        for (var i = 0; i < parts.Length && i < Keys.Length; i++)
            if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                data[Keys[i]] = Keys[i].StartsWith("gpu.vram") ? value / 1024 : value;
    }
}
