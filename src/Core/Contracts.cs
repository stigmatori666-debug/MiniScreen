using System.Collections.Generic;
using System.Drawing;
using System.Text.Json;

namespace MiniScreen.Core;

// Три точки расширения. Новый модуль = новый файл с классом, который реализует
// один из интерфейсов: он подхватывается сам (см. Modules.cs), остальной код не меняется.

/// <summary>Источник данных: кладёт значения в общий словарь под ключами вида "cpu.load".</summary>
public interface ISensor
{
    void Read(IDictionary<string, object> data);
}

/// <summary>Элемент на экране.</summary>
public interface IWidget
{
    string Type { get; }
    void Draw(Graphics g, WidgetConfig config, Frame frame);
}

/// <summary>Куда раз в секунду отдавать свежие показания (настоящий экран, файл и т.п.).</summary>
public interface IOutput
{
    string Name { get; }
    void Send(IReadOnlyDictionary<string, object> data);
}

/// <summary>Данные для отрисовки одного кадра.</summary>
public sealed record Frame(
    IReadOnlyDictionary<string, object> Data,
    IReadOnlyDictionary<string, float[]> History);

public sealed class WidgetConfig
{
    public string Type { get; set; } = "text";
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 200;
    public int H { get; set; } = 80;
    public Dictionary<string, JsonElement> Options { get; set; } = new();

    public string Str(string key, string fallback) =>
        Options.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;

    public float Num(string key, float fallback) =>
        Options.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;
}

public sealed class Theme
{
    public int Width { get; set; } = 1024;
    public int Height { get; set; } = 600;
    public string BackgroundTop { get; set; } = "#0b1020";
    public string BackgroundBottom { get; set; } = "#1b2a4a";
    /// <summary>Имя картинки из папки assets (необязательно).</summary>
    public string? BackgroundImage { get; set; }
    public List<WidgetConfig> Widgets { get; set; } = new();
}
