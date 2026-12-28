using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

internal static class Percent
{
    public static readonly Field Source = new("data", "Что показывать", "select", "Cpu_Freq", new Choice[]
    {
        new("Cpu_Freq", "Загрузка процессора"), new("Gpu_Load", "Загрузка видеокарты"),
        new("Memory_Load", "Загрузка памяти"), new("Vram_Load", "Загрузка видеопамяти"),
        new("Disk_Load", "Занято на системном диске"),
    });

    /// <summary>Значение 0..1 для предпросмотра.</summary>
    /// <summary>Доля без округления до процента: для плавного движения.</summary>
    public static float Exact(WidgetConfig c, Frame frame)
    {
        float? Read(string key) => frame.Data.TryGetValue(key, out var v) && v is float f ? f : null;
        var exact = c.Str("data", "Cpu_Freq") switch
        {
            "Cpu_Freq" => Read("cpu.load"), "Gpu_Load" => Read("gpu.load"), "Memory_Load" => Read("ram.load"), _ => null,
        };
        return exact is { } value ? Math.Clamp(value / 100, 0, 1) : Of(c, frame);
    }

    public static float Of(WidgetConfig c, Frame frame)
    {
        var item = DataCatalog.Items.FirstOrDefault(i => i.Key == c.Str("data", "Cpu_Freq"));
        var text = item?.Text(frame.Data).TrimEnd('%') ?? "";
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v / 100, 0, 1) : 0;
    }
}

/// <summary>Живая полоска 0..100%.</summary>
public sealed class Bar : ILiveWidget, IScreenMoving
{
    public string Type => "bar";
    public string Title => "Полоска";
    public (int W, int H) DefaultSize => (270, 20);
    public IReadOnlyList<Field> Fields { get; } = new[] { Percent.Source, new Field("color", "Цвет", "color", "#2dd4bf") };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        using var back = new SolidBrush(Color.FromArgb(60, 70, 80));
        using var front = new SolidBrush(Paint.Parse(c.Str("color", "#2dd4bf")));
        g.FillRectangle(back, c.X, c.Y, c.W, c.H);
        if (!frame.ScreenMoves) g.FillRectangle(front, c.X, c.Y, c.W * Percent.Of(c, frame), c.H);
    }

    public IEnumerable<ScreenItem> Moving(WidgetConfig c, Frame frame) =>
        new[] { ScreenItem.Bar(new Rectangle(c.X, c.Y, c.W, c.H), Paint.Parse(c.Str("color", "#2dd4bf")), Percent.Of(c, frame)) };

    public IEnumerable<ThemeElement> ToScreen(WidgetConfig c) => new[]
    {
        Element(c.X, c.Y, c.W, c.H, c.Str("data", "Cpu_Freq"), Paint.ThemeColor(c.Str("color", "#2dd4bf"))),
    };

    public static ThemeElement Element(int x, int y, int w, int h, string data, string color) =>
        new(new[]
        {
            ("z", "2"), ("y", $"{y}"), ("x", $"{x}"), ("w", $"{w}"), ("type", "102"),
            ("system_data_name", data), ("system_data_flag", "1"), ("scale", "1"),
            ("rotate", "0"), ("lock", "1"), ("lineargradient_flag", "0"), ("lineargradient_color", color),
            ("itemName", "bar"), ("h", $"{h}"), ("front_color", color), ("corner_radius", "6"),
            ("border_width", "0"), ("border_color", "r=0,g=0,b=0,a=0"), ("back_color", "r=60,g=70,b=80,a=255"),
        }, HasResourceSlot: false);
}

/// <summary>Все ядра процессора: по живой полоске на каждое.</summary>
public sealed class Cores : ILiveWidget, IScreenMoving
{
    public string Type => "cores";
    public string Title => "Ядра процессора";
    public (int W, int H) DefaultSize => (600, 200);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("color", "Цвет", "color", "#2dd4bf"), new("columns", "Столбцов", "number", 2),
    };

    private static IEnumerable<(int Core, Rectangle Area)> Grid(WidgetConfig c)
    {
        var count = Math.Min(Environment.ProcessorCount, 64);
        var columns = (int)Math.Clamp(c.Num("columns", 2), 1, 8);
        var rows = (count + columns - 1) / columns;
        const int gap = 16;
        var width = Math.Max(4, (c.W - gap * (columns - 1)) / columns);
        var step = (float)c.H / rows;
        for (var i = 0; i < count; i++)
            yield return (i, new Rectangle(c.X + i / rows * (width + gap), c.Y + (int)(i % rows * step),
                width, Math.Max(2, (int)(step * 0.7f))));
    }

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        using var back = new SolidBrush(Color.FromArgb(60, 70, 80));
        using var front = new SolidBrush(Paint.Parse(c.Str("color", "#2dd4bf")));
        foreach (var (core, area) in Grid(c))
        {
            var load = frame.Data.TryGetValue($"core.{core}", out var v) ? (float)v / 100 : 0;
            g.FillRectangle(back, area);
            if (!frame.ScreenMoves) g.FillRectangle(front, area.X, area.Y, area.Width * load, area.Height);
        }
    }

    public IEnumerable<ScreenItem> Moving(WidgetConfig c, Frame frame)
    {
        var color = Paint.Parse(c.Str("color", "#2dd4bf"));
        return Grid(c).Select(cell => ScreenItem.Bar(cell.Area, color,
            frame.Data.TryGetValue($"core.{cell.Core}", out var v) ? (float)v / 100 : 0));
    }

    public IEnumerable<ThemeElement> ToScreen(WidgetConfig c)
    {
        var color = Paint.ThemeColor(c.Str("color", "#2dd4bf"));
        return Grid(c).Select(cell =>
            Bar.Element(cell.Area.X, cell.Area.Y, cell.Area.Width, cell.Area.Height, $"Core_{cell.Core}", color));
    }
}

/// <summary>Живое кольцо 0..100%.</summary>
public sealed class Ring : ILiveWidget
{
    public string Type => "ring";
    public string Title => "Кольцо";
    public (int W, int H) DefaultSize => (140, 140);
    public IReadOnlyList<Field> Fields { get; } = new[]
    {
        Percent.Source, new Field("color", "Цвет", "color", "#2dd4bf"), new Field("thickness", "Толщина", "number", 12),
    };

    private static int Thickness(WidgetConfig c) => (int)Math.Clamp(c.Num("thickness", 12), 2, 60);

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var t = Thickness(c);
        var size = Math.Max(1, Math.Min(c.W, c.H) - t);
        var area = new Rectangle(c.X + t / 2, c.Y + t / 2, size, size);
        using var back = new Pen(Color.FromArgb(60, 70, 80), t);
        using var front = new Pen(Paint.Parse(c.Str("color", "#2dd4bf")), t);
        g.DrawEllipse(back, area);
        g.DrawArc(front, area, -90, 360 * Percent.Of(c, frame));
    }

    public IEnumerable<ThemeElement> ToScreen(WidgetConfig c) => new ThemeElement[] { new(new[]
    {
        ("z", "2"), ("y", $"{c.Y}"), ("x", $"{c.X}"), ("type", "101"),
        ("system_data_name", c.Str("data", "Cpu_Freq")), ("system_data_flag", "1"), ("scale", "1"), ("rotate", "0"),
        ("radius", $"{Math.Min(c.W, c.H) / 2}"), ("margin", $"{Thickness(c)}"), ("lock", "1"), ("itemName", "ring"),
        ("front_color", Paint.ThemeColor(c.Str("color", "#2dd4bf"))), ("back_color", "r=60,g=70,b=80,a=255"),
    }, HasResourceSlot: false) };
}
