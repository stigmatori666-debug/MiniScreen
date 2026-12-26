using System;
using System.Collections.Generic;
using System.Globalization;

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

    public static readonly IReadOnlyList<Item> Items = new Item[]
    {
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
        // Нужны штатным темам экрана; своих датчиков пока нет.
        new("Cpu_Temp", "Температура процессора", "--", d => Number(d, "cpu.temp", "0", "℃"), false),
        new("Cpu_Fan", "Вентилятор процессора", "--", d => Number(d, "cpu.fan", "0", "RPM"), false),
    };
}
