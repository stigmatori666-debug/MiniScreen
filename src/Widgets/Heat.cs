using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Цвет по нагреву: холодно синий, дальше зелёный, жёлтый и красный.</summary>
public static class HeatColor
{
    private static readonly Color Blue = Color.FromArgb(59, 130, 246), Green = Color.FromArgb(34, 210, 100),
        Yellow = Color.FromArgb(250, 204, 21), Orange = Color.FromArgb(255, 122, 24), Red = Color.FromArgb(255, 45, 55);

    /// <summary>Пороги в настройках: до какой температуры зелёный и с какой красный.</summary>
    public static readonly Field GreenTo = new("green", "Зелёный до, ℃", "number", 45), RedFrom = new("red", "Красный с, ℃", "number", 80);

    public static readonly Field Source = new("source", "Следить за", "select", "max", new Choice[]
    {
        new("max", "Что горячее: процессор или видеокарта"), new("cpu.temp", "Процессор"), new("gpu.temp", "Видеокарта"),
    });

    public static float Temperature(WidgetConfig c, Frame frame)
    {
        var source = c.Str("source", "max");
        var keys = source == "max" ? new[] { "cpu.temp", "gpu.temp" } : new[] { source };
        return keys.Select(k => frame.Data.TryGetValue(k, out var v) && v is float f ? f : 0f).Max();
    }

    public static Color For(WidgetConfig c, Frame frame)
    {
        var (t, green, red) = (Temperature(c, frame), c.Num("green", 45), c.Num("red", 80));
        red = Math.Max(green + 5, red);
        var span = red - green;
        var stops = new[]
        {
            (At: green - 12, Color: Blue), (At: green - 5, Color: Green), (At: green, Color: Green),
            (At: green + span * 0.3f, Color: Yellow), (At: green + span * 0.65f, Color: Orange), (At: red, Color: Red),
        };
        if (t <= stops[0].At) return Blue;
        for (var i = 1; i < stops.Length; i++)
        {
            if (t > stops[i].At) continue;
            var (a, b) = (stops[i - 1], stops[i]);
            var k = (t - a.At) / Math.Max(0.1f, b.At - a.At);
            return Color.FromArgb((int)(a.Color.R + (b.Color.R - a.Color.R) * k), (int)(a.Color.G + (b.Color.G - a.Color.G) * k),
                (int)(a.Color.B + (b.Color.B - a.Color.B) * k));
        }
        return Red;
    }

    /// <summary>Насколько горячо: 0 — зелёная зона, 1 — красная.</summary>
    public static float Part(WidgetConfig c, Frame frame) =>
        Math.Clamp((Temperature(c, frame) - c.Num("green", 45)) / Math.Max(5, c.Num("red", 80) - c.Num("green", 45)), 0, 1);
}

/// <summary>Свечение снизу, которое меняет цвет и силу вместе с нагревом.</summary>
public sealed class Heat : IWidget
{
    private const int W = 96, H = 56;

    public string Type => "heat";
    public string Title => "Свечение нагрева";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        HeatColor.Source,
        HeatColor.GreenTo, HeatColor.RedFrom,
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var part = HeatColor.Part(c, frame);
        var color = HeatColor.For(c, frame);
        // Горячее — ярче и чуть «дышит».
        var power = 0.3 + 0.45 * part + (part > 0.8 ? 0.16 * Math.Sin(frame.Time * 4.5) : 0);
        var pixels = new int[W * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var dx = (x - W / 2.0) / (W * 0.62);
                var dy = (y - H * 1.05) / (H * 0.95);
                var d = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy));
                pixels[y * W + x] = Color.FromArgb((int)(255 * Math.Clamp(power * Math.Pow(d, 0.8) * 1.6, 0, 1)), color).ToArgb();
            }
        using var small = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        var data = small.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        small.UnlockBits(data);
        Motion.Stretch(g, small, new Rectangle(c.X, c.Y, c.W, c.H));
        Embers(g, c, color, part, frame.Time);
    }

    /// <summary>Искры снизу: чем горячее, тем их больше и тем выше летят.</summary>
    private static void Embers(Graphics g, WidgetConfig c, Color color, float part, double time)
    {
        var random = new Random(5);
        using var brush = new SolidBrush(color);
        for (var i = 0; i < 90; i++)
        {
            double x = random.NextDouble() * c.W, speed = 40 + random.NextDouble() * 110, start = random.NextDouble(), size = 2 + random.NextDouble() * 4;
            var from = i / 90f * 0.9f; // своя «температура включения»: искры прибавляются постепенно
            if (part <= from) continue;
            var reach = c.H * (0.3 + 0.7 * part);
            var up = (start * reach + time * speed) % reach;
            var life = 1 - up / reach;
            var px = (float)(c.X + x + Math.Sin(time * 1.7 + i) * 14);
            var py = (float)(c.Y + c.H - up);
            var alpha = (int)(230 * life * Math.Min(1, (part - from) * 6));
            brush.Color = Color.FromArgb(alpha / 4, color);
            g.FillEllipse(brush, px - (float)size, py - (float)size, (float)size * 2, (float)size * 2);
            brush.Color = Color.FromArgb(alpha, ControlPaintLight(color));
            g.FillEllipse(brush, px - (float)size / 2, py - (float)size / 2, (float)size, (float)size);
        }
    }

    private static Color ControlPaintLight(Color c) => Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2);
}

/// <summary>Вентилятор: крутится тем быстрее, чем быстрее настоящий, и краснеет от нагрева.</summary>
public sealed class Fan : IWidget
{
    private const int Blades = 7;

    private sealed class Spin { public double Angle, Time; }
    private static readonly ConditionalWeakTable<WidgetConfig, Spin> Spins = new();

    public string Type => "fan";
    public string Title => "Вентилятор (крутится)";
    public (int W, int H) DefaultSize => (260, 260);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("speed", "Чей вентилятор", "select", "gpu.fan", new Choice[] { new("gpu.fan", "Видеокарта"), new("cpu.fan", "Процессор") }
            .Concat(Enumerable.Range(1, 8).Select(i => new Choice($"fan.{i}", $"Разъём {i} на плате"))).ToList()),
        HeatColor.Source, HeatColor.GreenTo, HeatColor.RedFrom,
        new("color", "Цвет лопастей", "color", "#f4f6ff"),
    };

    /// <summary>Скорость в долях от полной: видеокарта отдаёт проценты, плата — обороты.</summary>
    public static float Speed(string key, IReadOnlyDictionary<string, object> data) =>
        data.TryGetValue(key, out var v) && v is float f ? Math.Clamp(f / (key == "gpu.fan" ? 100 : 2000), 0, 1) : 0;

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var speed = Speed(c.Str("speed", "gpu.fan"), frame.Data);
        var color = HeatColor.For(c, frame);
        var white = Paint.Parse(c.Str("color", "#f4f6ff"));
        // Угол копится от кадра к кадру: при смене скорости лопасти не прыгают.
        var spin = Spins.GetOrCreateValue(c);
        var passed = Math.Clamp(frame.Time - spin.Time, 0, 0.1);
        spin.Time = frame.Time;
        // Стоящий вентилятор стоит. Быстрее 1,6 оборота не крутим: на 30 кадрах лопасти поехали бы назад.
        if (speed > 0) spin.Angle = (spin.Angle + passed * 360 * (0.2 + 1.4 * speed)) % 360;

        var radius = Math.Min(c.W, c.H) / 2f;
        var state = g.Save();
        g.TranslateTransform(c.X + c.W / 2f, c.Y + c.H / 2f);
        var edge = radius * 0.91f;
        // Светящееся кольцо цвета нагрева, как подсветка на настоящем вентиляторе.
        for (var i = 6; i >= 1; i--)
        {
            using var halo = new Pen(Color.FromArgb(20, color), radius * 0.05f * i);
            g.DrawEllipse(halo, -edge, -edge, edge * 2, edge * 2);
        }
        using (var disc = new SolidBrush(Color.FromArgb(175, 6, 8, 14)))
            g.FillEllipse(disc, -edge, -edge, edge * 2, edge * 2);
        using (var track = new Pen(Color.FromArgb(150, color), radius * 0.05f))
            g.DrawEllipse(track, -edge, -edge, edge * 2, edge * 2);
        // Два бегущих огня по кольцу: заметно с любого расстояния.
        var run = (float)(frame.Time * (60 + 240 * speed) % 360);
        for (var head = 0; head < 2; head++)
            for (var i = 0; i < 8; i++)
            {
                using var light = new Pen(Color.FromArgb(230 - i * 28, 255, 255, 255), radius * 0.05f);
                g.DrawArc(light, -edge, -edge, edge * 2, edge * 2, run + head * 180 - i * 7, 8);
            }

        using var path = new GraphicsPath();
        var r = radius * 0.8f;
        path.AddBezier(new PointF(0, 0), new PointF(r * 0.2f, -r * 0.6f), new PointF(r * 0.75f, -r * 0.68f), new PointF(r * 0.97f, -r * 0.2f));
        path.AddBezier(new PointF(r * 0.97f, -r * 0.2f), new PointF(r * 0.62f, -r * 0.2f), new PointF(r * 0.3f, r * 0.02f), new PointF(0, 0));
        // След за лопастями: чем быстрее крутится, тем заметнее.
        for (var trail = 3; trail >= 0; trail--)
        {
            var turn = g.Save();
            g.RotateTransform((float)spin.Angle - trail * 9 * speed);
            using var blade = new LinearGradientBrush(new PointF(0, 0), new PointF(r, -r * 0.5f),
                Color.FromArgb(trail == 0 ? 255 : (int)(60 * speed) / trail, white),
                Color.FromArgb(trail == 0 ? 200 : (int)(40 * speed) / trail, white));
            for (var i = 0; i < Blades; i++)
            {
                g.FillPath(blade, path);
                g.RotateTransform(360f / Blades);
            }
            g.Restore(turn);
        }
        using var hub = new SolidBrush(Color.FromArgb(16, 20, 28));
        g.FillEllipse(hub, -radius * 0.22f, -radius * 0.22f, radius * 0.44f, radius * 0.44f);
        using var rim = new Pen(color, radius * 0.04f);
        g.DrawEllipse(rim, -radius * 0.22f, -radius * 0.22f, radius * 0.44f, radius * 0.44f);
        using var dot = new SolidBrush(color);
        g.FillEllipse(dot, -radius * 0.07f, -radius * 0.07f, radius * 0.14f, radius * 0.14f);
        g.Restore(state);
    }
}
