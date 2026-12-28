using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>
/// Всё, что можно вывести живым значением. Одна запись на значение: имя на экране, название
/// в редакторе и формат. Экран и предпросмотр берут текст отсюда, поэтому они совпадают.
/// </summary>
public static class DataCatalog
{
    public sealed record Item(string Key, string Title, string Sample,
        Func<IReadOnlyDictionary<string, object>, string> Text, bool Available = true);

    private static string Number(IReadOnlyDictionary<string, object> d, string key, string format, string unit) =>
        d.TryGetValue(key, out var v) && v is float f ? f.ToString(format, CultureInfo.InvariantCulture) + unit : "--";

    public static readonly IReadOnlyList<Item> Items = Build();

    private static IReadOnlyList<Item> Build() => Basic.Concat(
        // Свободное место на каждом диске: Disk_C, Disk_D, …
        System.IO.DriveInfo.GetDrives().Where(d => d.DriveType == System.IO.DriveType.Fixed).Select(d => d.Name[0]).Select(letter =>
            new Item($"Disk_{letter}", $"Свободно на диске {letter}", "240GB", d => Number(d, $"disk.{letter}.free", "0", "GB")))).Concat(
        // Разъёмы вентиляторов на плате: Fan_1, Fan_2, …
        Enumerable.Range(1, 8).Select(i =>
            new Item($"Fan_{i}", $"Вентилятор, разъём {i}", "900RPM", d => Number(d, $"fan.{i}", "0", "RPM")))).Concat(
        // По значению на каждое ядро: Core_0, Core_1, …
        Enumerable.Range(0, Math.Min(Environment.ProcessorCount, 64)).Select(i =>
            new Item($"Core_{i}", $"Ядро {i + 1}", "50%", d => Number(d, $"core.{i}", "0", "%")))).ToList();

    // Буст: частота заметно выше базовой. Нет частоты или базовой: не пишем ничего, чтобы не выдумывать.
    private static string Boost(IReadOnlyDictionary<string, object> d, string what) =>
        d.TryGetValue(what + ".clock", out var c) && d.TryGetValue(what + ".base", out var b)
            ? (float)c > (float)b * 1.01f ? "БУСТ" : "без буста" : " ";

    private static Item[] Basic => new Item[]
    {
        new("Cores_Busy", "Занято ядер", "5/16", d =>
            d.TryGetValue("core.busy", out var b) && d.TryGetValue("core.count", out var n) ? $"{Convert.ToSingle(b):0}/{Convert.ToSingle(n):0}" : "--"),
        new("Vram_Used", "Занято видеопамяти", "4.2GB", d => Number(d, "gpu.vram.used", "0.0", "GB")),
        new("Memory_Of", "Память: занято из всей", "11.0 / 32 ГБ", d =>
            d.TryGetValue("ram.used", out var u) && d.TryGetValue("ram.total", out var t)
                ? string.Create(CultureInfo.InvariantCulture, $"{(float)u:0.0} / {(float)t:0} ГБ") : "--"),
        new("Cpu_Boost", "Процессор в бусте или нет", "БУСТ", d => Boost(d, "cpu")),
        new("Gpu_Boost", "Видеокарта в бусте или нет", "БУСТ", d => Boost(d, "gpu")),
        new("Vram_Of", "Видеопамять: занято из всей", "4.2 / 16 ГБ", d =>
            d.TryGetValue("gpu.vram.used", out var u) && d.TryGetValue("gpu.vram.total", out var t)
                ? string.Create(CultureInfo.InvariantCulture, $"{(float)u:0.0} / {(float)t:0} ГБ") : "--"),
        new("Vram_Load", "Загрузка видеопамяти", "35%", d =>
            d.TryGetValue("gpu.vram.used", out var u) && d.TryGetValue("gpu.vram.total", out var t)
                ? (100 * (float)u / (float)t).ToString("0", CultureInfo.InvariantCulture) + "%" : "--"),
        new("Disk_Load", "Занято на системном диске", "62%", d => Number(d, "disk.load", "0", "%")),
        new("Disk_Free", "Свободно на системном диске", "240GB", d => Number(d, "disk.free", "0", "GB")),
        new("Uptime", "Компьютер работает", "3:25", d => d.TryGetValue("uptime", out var s)
            ? $"{(int)((float)s / 3600)}:{(int)((float)s / 60) % 60:00}" : "--"),
        new("time", "Время", "22:30:00", _ => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
        new("date", "Дата", "2026-12-26", _ => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        new("Cpu_Freq", "Загрузка процессора", "88%", d => Number(d, "cpu.load", "0", "%")), // имя задано экраном
        new("Gpu_Load", "Загрузка видеокарты", "88%", d => Number(d, "gpu.load", "0", "%")),
        new("GPU_Temp", "Температура видеокарты", "48℃", d => Number(d, "gpu.temp", "0", "℃")),
        new("Gpu_Fan", "Вентилятор видеокарты", "40%", d => Number(d, "gpu.fan", "0", "%")),
        new("Gpu_Power", "Мощность видеокарты, Вт", "120", d => Number(d, "gpu.power", "0", "")),
        new("Memory_Load", "Загрузка памяти", "88%", d => Number(d, "ram.load", "0", "%")),
        new("Memory_Used", "Занято памяти", "10.0GB", d => Number(d, "ram.used", "0.0", "GB")),
        new("Memory_Available", "Свободно памяти", "22.0GB", d =>
            d.TryGetValue("ram.total", out var t) && d.TryGetValue("ram.used", out var u)
                ? ((float)t - (float)u).ToString("0.0", CultureInfo.InvariantCulture) + "GB" : "--"),
        new("Net_Down", "Скорость загрузки, МБ/с", "0.00", d => Number(d, "net.down", "0.00", "")),
        new("Net_Up", "Скорость отдачи, МБ/с", "0.00", d => Number(d, "net.up", "0.00", "")),
        new("Message", "Сообщение", "Здесь будет сообщение",
            d => d.TryGetValue("message", out var m) ? (string)m : " "),
        new("Claude", "Строка Claude", "Claude 22:30: здесь мои сообщения",
            d => d.TryGetValue("claude", out var m) ? (string)m : " "),
        // Ниже то, что даёт запущенный MSI Afterburner; без него будет «--».
        new("Cpu_Temp", "Температура процессора", "55℃", d => Number(d, "cpu.temp", "0", "℃")),
        new("Cpu_Clock", "Частота процессора, МГц", "4800", d => Number(d, "cpu.clock", "0", "")),
        new("Cpu_Power", "Мощность процессора, Вт", "90", d => Number(d, "cpu.power", "0", "")),
        new("Fps", "Кадров в секунду в игре", "144", d => Number(d, "game.fps", "0", "")),
        new("Frametime", "Время кадра, мс", "6.9", d => Number(d, "game.frametime", "0.0", "")),
        new("Gpu_Clock", "Частота видеокарты, МГц", "2610", d => Number(d, "gpu.clock", "0", "")),
        new("Gpu_Mem_Clock", "Частота видеопамяти, МГц", "11700", d => Number(d, "gpu.memclock", "0", "")),
        new("Cpu_Name", "Название процессора", "Core i5-14600KF", d => d.TryGetValue("cpu.name", out var c) ? (string)c : " "),
        new("Gpu_Name", "Название видеокарты", "RTX 4080 SUPER", d => d.TryGetValue("gpu.name", out var g) ? (string)g : " "),
        new("Ram_Clock", "Частота оперативной памяти, МГц", "6000", d => Number(d, "ram.clock", "0", "")),
        // Эти три и вентиляторы платы даёт помощник датчиков (папка helper).
        new("Ram_Temp", "Температура оперативной памяти", "40℃", d => Number(d, "ram.temp", "0", "℃")),
        new("Gpu_Hotspot", "Горячая точка видеокарты", "60℃", d => Number(d, "gpu.hotspot", "0", "℃")),
        new("Gpu_Mem_Temp", "Температура видеопамяти", "60℃", d => Number(d, "gpu.memtemp", "0", "℃")),
        // Игровой режим: копится с запуска игры.
        new("Game_Avg", "Игра: средний FPS", "118", d => Number(d, "game.avg", "0", "")),
        new("Game_Low", "Игра: минимальный FPS", "82", d => Number(d, "game.low", "0", "")),
        new("Game_PeakGpu", "Игра: пик температуры видеокарты", "71℃", d => Number(d, "game.peak.gpu", "0", "℃")),
        new("Game_PeakCpu", "Игра: пик температуры процессора", "76℃", d => Number(d, "game.peak.cpu", "0", "℃")),
        // Погода: город задаётся в настройках программы.
        new("Weather_Temp", "Погода: температура", "14°", d => Number(d, "weather.temp", "0", "°")),
        new("Weather_Feels", "Погода: ощущается", "13°", d => Number(d, "weather.feels", "0", "°")),
        new("Weather_Max", "Погода: днём", "21°", d => Number(d, "weather.max", "0", "°")),
        new("Weather_Min", "Погода: ночью", "10°", d => Number(d, "weather.min", "0", "°")),
        new("Weather_Humidity", "Погода: влажность", "80%", d => Number(d, "weather.humidity", "0", "%")),
        new("Weather_Wind", "Погода: ветер, м/с", "2.0", d => Number(d, "weather.wind", "0.0", "")),
        new("Weather_Text", "Погода: словами", "В основном ясно", d => d.TryGetValue("weather.text", out var w) ? (string)w : "Укажите город"),
        new("Weather_City", "Погода: город", "Город", d => d.TryGetValue("weather.city", out var c) ? (string)c : " "),
        new("Cpu_Fan", "Вентилятор процессора", "--", d => Number(d, "cpu.fan", "0", "RPM")),
    };
}
