using System.Collections.Generic;
using System.Drawing;
using System.Text.Json;

namespace MiniScreen.Core;

// Точки расширения. Новый модуль = новый файл с классом, реализующим один из интерфейсов:
// он подхватывается сам (Modules.cs), редактор строит для него настройки по Fields.

/// <summary>Источник данных: кладёт значения в общий словарь под ключами вида "cpu.load".</summary>
public interface ISensor
{
    void Read(IDictionary<string, object> data);
}

/// <summary>Элемент фона: рисуется на компьютере и на экране остаётся неподвижным.</summary>
public interface IWidget
{
    string Type { get; }
    string Title { get; }
    (int W, int H) DefaultSize { get; }
    IReadOnlyList<Field> Fields { get; }
    void Draw(Graphics g, WidgetConfig config, Frame frame);
}

/// <summary>Живой элемент: на компьютере только предпросмотр, на экране его обновляет сам экран.</summary>
public interface ILiveWidget : IWidget
{
    IEnumerable<ThemeElement> ToScreen(WidgetConfig config);
}

/// <summary>Пометка: элемент сам движется каждый кадр (вентилятор, пламя). Тему с ним компьютер шлёт полными кадрами.</summary>
public interface IAnimated { }

/// <summary>Элемент с движением, которое экран умеет рисовать сам (device/effects.h): тогда компьютер
/// не шлёт ради него полные кадры.</summary>
public interface IOnScreen : IWidget
{
    /// <summary>Отдаёт своё движение экрану. true — сам элемент компьютеру рисовать не нужно.</summary>
    bool OnScreen(WidgetConfig config, Frame frame, Live.ScreenEffects effects);
}

/// <summary>Элемент, движение которого экран может взять на себя (device/items.h).</summary>
public interface IScreenMoving : IWidget
{
    IEnumerable<ScreenItem> Moving(WidgetConfig config, Frame frame);
}

/// <summary>Полоска (одно значение) или график (точки), всё в долях 0..1.</summary>
public sealed record ScreenItem(byte Kind, Rectangle Area, Color Color, float[] Values)
{
    public static ScreenItem Bar(Rectangle area, Color color, float value) => new(0, area, color, new[] { value });
    public static ScreenItem Graph(Rectangle area, Color color, float[] values) => new(1, area, color, values);
}

/// <summary>Куда раз в секунду отдавать свежие показания.</summary>
public interface IOutput
{
    string Name { get; }
    void Send(IReadOnlyDictionary<string, object> data);
}

/// <summary>Элемент файла темы экрана. NeedsFont — к нему нужен файл шрифта;
/// у колец и полосок в файле нет поля вложения (HasResourceSlot = false).</summary>
public sealed record ThemeElement(IReadOnlyList<(string Key, string Value)> Properties, bool NeedsFont = false, bool HasResourceSlot = true);

/// <summary>Настройка элемента в редакторе. Kind: text, number, color, select.</summary>
public sealed record Field(string Key, string Title, string Kind, object Default, IReadOnlyList<Choice>? Choices = null);

public sealed record Choice(string Value, string Title);

/// <summary>Данные для отрисовки одного кадра.</summary>
public sealed record Frame(IReadOnlyDictionary<string, object> Data, string Root,
    IReadOnlyDictionary<string, float[]>? History = null, double Time = 0, // Time — секунды анимации, 0 — неподвижно
    bool ScreenMoves = false); // полоски и графики двигает сам экран: рисуем только их подложку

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

/// <summary>Когда показывать тему автоматически: в часы From–To и/или пока запущена программа App.</summary>
public sealed class AutoRule
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string App { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Empty => App.Length == 0 && (From.Length == 0 || To.Length == 0);
}

/// <summary>Одна тема — то, что сохраняется в themes/layouts/*.json.</summary>
public sealed class Layout
{
    public string Title { get; set; } = "Без названия";
    /// <summary>Одна строка для карточки в разделе «Оформление».</summary>
    public string About { get; set; } = "";
    public AutoRule Auto { get; set; } = new();
    public int Width { get; set; } = 1024;
    public int Height { get; set; } = 600;
    public string BackgroundTop { get; set; } = "#03070d";
    public string BackgroundBottom { get; set; } = "#0a1a22";
    public List<WidgetConfig> Widgets { get; set; } = new();
}
