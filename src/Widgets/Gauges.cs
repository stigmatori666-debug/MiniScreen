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
        new("Memory_Load", "Загрузка памяти"),
    });

    /// <summary>Значение 0..1 для предпросмотра.</summary>
    public static float Of(WidgetConfig c, Frame frame)
    {
        var item = DataCatalog.Items.FirstOrDefault(i => i.Key == c.Str("data", "Cpu_Freq"));
        var text = item?.Text(frame.Data).TrimEnd('%') ?? "";
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v / 100, 0, 1) : 0;
    }
}

/// <summary>Живая полоска 0..100%.</summary>
public sealed class Bar : ILiveWidget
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
        g.FillRectangle(front, c.X, c.Y, c.W * Percent.Of(c, frame), c.H);
    }

    public ThemeElement ToScreen(WidgetConfig c)
    {
        var color = Paint.ThemeColor(c.Str("color", "#2dd4bf"));
        return new(new[]
        {
            ("z", "2"), ("y", $"{c.Y}"), ("x", $"{c.X}"), ("w", $"{c.W}"), ("type", "102"),
            ("system_data_name", c.Str("data", "Cpu_Freq")), ("system_data_flag", "1"), ("scale", "1"),
            ("rotate", "0"), ("lock", "1"), ("lineargradient_flag", "0"), ("lineargradient_color", color),
            ("itemName", "bar"), ("h", $"{c.H}"), ("front_color", color), ("corner_radius", "6"),
            ("border_width", "0"), ("border_color", "r=0,g=0,b=0,a=0"), ("back_color", "r=60,g=70,b=80,a=255"),
        }, HasResourceSlot: false);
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

    public ThemeElement ToScreen(WidgetConfig c) => new(new[]
    {
        ("z", "2"), ("y", $"{c.Y}"), ("x", $"{c.X}"), ("type", "101"),
        ("system_data_name", c.Str("data", "Cpu_Freq")), ("system_data_flag", "1"), ("scale", "1"), ("rotate", "0"),
        ("radius", $"{Math.Min(c.W, c.H) / 2}"), ("margin", $"{Thickness(c)}"), ("lock", "1"), ("itemName", "ring"),
        ("front_color", Paint.ThemeColor(c.Str("color", "#2dd4bf"))), ("back_color", "r=60,g=70,b=80,a=255"),
    }, HasResourceSlot: false);
}
