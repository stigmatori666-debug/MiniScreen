using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;

// Единственная часть с правами администратора: читает датчики и отдаёт их программе по каналу
// «MiniScreen.sensors», по строке «ключ=значение;…». Команд не принимает и на диск не пишет.
// Пока программа не запущена, датчики не опрашиваются.
internal static class SensorHelper
{
    private static void Main()
    {
        using var once = new Mutex(true, "MiniScreen.SensorHelper", out var first);
        if (!first) return;
        Computer? computer = null;
        var absent = 0;
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "MiniScreen.sensors", PipeDirection.Out);
                pipe.Connect(2000);
                absent = 0;
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                if (computer is null)
                {
                    computer = new Computer { IsCpuEnabled = true, IsMotherboardEnabled = true, IsMemoryEnabled = true, IsGpuEnabled = true };
                    computer.Open();
                }
                using var frames = new Frames(); // считаем кадры, только пока программа слушает
                while (true)
                {
                    writer.WriteLine(Read(computer, frames));
                    Thread.Sleep(2000);
                }
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                // Программы нет: второй монитор никто не показывает, отключаем (даём время на перезапуск).
                if (++absent == 3) try { MiniScreen.Live.VirtualMonitor.Detach(); } catch (Exception x) when (x is EntryPointNotFoundException or DllNotFoundException) { }
                Thread.Sleep(3000); // программа ещё не запущена или закрылась
            }
        }
    }

    private static string Read(Computer computer, Frames frames)
    {
        var values = new Dictionary<string, float>();
        var fan = 0;
        foreach (var hardware in computer.Hardware)
        {
            var sensors = new List<ISensor>();
            Collect(hardware, sensors);
            if (hardware.HardwareType == HardwareType.Cpu)
            {
                var temps = sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value > 0).ToList();
                var temp = temps.FirstOrDefault(s => s.Name == "CPU Package") ?? temps.FirstOrDefault();
                if (temp?.Value is { } t) values["cpu.temp"] = t;
                var clocks = sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.Contains("Core") && s.Value > 0).ToList();
                if (clocks.Count > 0) values["cpu.clock"] = clocks.Max(s => s.Value!.Value);
                var power = sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Name == "CPU Package");
                if (power?.Value is { } p) values["cpu.power"] = p;
            }
            else if (hardware.HardwareType == HardwareType.GpuNvidia || hardware.HardwareType == HardwareType.GpuAmd)
            {
                var hot = sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name == "GPU Hot Spot");
                if (hot?.Value is { } h) values["gpu.hotspot"] = h;
                var junction = sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Name == "GPU Memory Junction");
                if (junction?.Value is { } j) values["gpu.memtemp"] = j;
            }
            else if (hardware.HardwareType == HardwareType.Memory)
            {
                // Самая горячая из планок; пороги датчика (пределы) пропускаем.
                foreach (var sensor in sensors.Where(s => s.SensorType == SensorType.Temperature && s.Name.Contains("DIMM") && s.Value > 0))
                    values["ram.temp"] = values.TryGetValue("ram.temp", out var old) ? Math.Max(old, sensor.Value!.Value) : sensor.Value!.Value;
            }
            else
                foreach (var sensor in sensors.Where(s => s.SensorType == SensorType.Fan))
                {
                    fan++; // номер разъёма не меняется, даже если вентилятор стоит
                    if (fan <= 8 && sensor.Value is { } speed) values[$"fan.{fan}"] = speed;
                }
        }
        frames.Read(values);
        return string.Join(";", values.Select(v => v.Key + "=" + v.Value.ToString("0.#", CultureInfo.InvariantCulture)));
    }

    private static void Collect(IHardware hardware, List<ISensor> into)
    {
        hardware.Update();
        into.AddRange(hardware.Sensors);
        foreach (var part in hardware.SubHardware) Collect(part, into);
    }
}
