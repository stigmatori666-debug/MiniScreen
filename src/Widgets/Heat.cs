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
    private static readonly (float At, Color Color)[] Stops =
    {
        (0f, Color.FromArgb(59, 130, 246)), (0.4f, Color.FromArgb(34, 197, 94)),
        (0.7f, Color.FromArgb(250, 190, 40)), (1f, Color.FromArgb(239, 58, 58)),
    };

    public static readonly Field Source = new("source", "Следить за", "select", "max", new Choice[]
    {
        new("max", "Что горячее: процессор или видеокарта"), new("cpu.temp", "Процессор"), new("gpu.temp", "Видеокарта"),
    });

    /// <param name="part">0 — холодно, 1 — горячо.</param>
    public static Color At(float part)
    {
        part = Math.Clamp(part, 0, 1);
        var i = 1;
        while (i < Stops.Length - 1 && part > Stops[i].At) i++;
        var (a, b) = (Stops[i - 1], Stops[i]);
        var k = (part - a.At) / (b.At - a.At);
        return Color.FromArgb((int)(a.Color.R + (b.Color.R - a.Color.R) * k), (int)(a.Color.G + (b.Color.G - a.Color.G) * k),
            (int)(a.Color.B + (b.Color.B - a.Color.B) * k));
    }

    /// <summary>Где температура между «холодно» и «горячо»; без датчика — холодно.</summary>
    public static float Part(WidgetConfig c, Frame frame)
    {
        var source = c.Str("source", "max");
        var keys = source == "max" ? new[] { "cpu.temp", "gpu.temp" } : new[] { source };
        var temp = keys.Select(k => frame.Data.TryGetValue(k, out var v) && v is float f ? f : 0f).Max();
        var (cold, hot) = (c.Num("cold", 40), c.Num("hot", 85));
        return Math.Clamp((temp - cold) / Math.Max(1, hot - cold), 0, 1);
    }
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
        new("cold", "Холодно, ℃", "number", 40),
        new("hot", "Горячо, ℃", "number", 85),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var part = HeatColor.Part(c, frame);
        var color = HeatColor.At(part);
        // Горячее — ярче и чуть «дышит».
        var power = 0.32 + 0.3 * part + (part > 0.8 ? 0.1 * Math.Sin(frame.Time * 4) : 0);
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
    }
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
        HeatColor.Source,
        new("cold", "Холодно, ℃", "number", 40),
        new("hot", "Горячо, ℃", "number", 85),
    };

    /// <summary>Скорость в долях от полной: видеокарта отдаёт проценты, плата — обороты.</summary>
    public static float Speed(string key, IReadOnlyDictionary<string, object> data) =>
        data.TryGetValue(key, out var v) && v is float f ? Math.Clamp(f / (key == "gpu.fan" ? 100 : 2000), 0, 1) : 0;

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var speed = Speed(c.Str("speed", "gpu.fan"), frame.Data);
        var color = HeatColor.At(HeatColor.Part(c, frame));
        // Угол копится от кадра к кадру: при смене скорости лопасти не прыгают.
        var spin = Spins.GetOrCreateValue(c);
        var passed = Math.Clamp(frame.Time - spin.Time, 0, 0.1);
        spin.Time = frame.Time;
        // Стоящий вентилятор стоит. Быстрее 1,6 оборота не крутим: на 30 кадрах лопасти поехали бы назад.
        if (speed > 0) spin.Angle = (spin.Angle + passed * 360 * (0.2 + 1.4 * speed)) % 360;

        var radius = Math.Min(c.W, c.H) / 2f;
        var state = g.Save();
        g.TranslateTransform(c.X + c.W / 2f, c.Y + c.H / 2f);
        using (var disc = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
            g.FillEllipse(disc, -radius, -radius, radius * 2, radius * 2);
        var edge = radius * 0.93f;
        using (var track = new Pen(Color.FromArgb(40, 255, 255, 255), radius * 0.07f))
            g.DrawEllipse(track, -edge, -edge, edge * 2, edge * 2);
        // Дуга по кругу показывает скорость.
        if (speed > 0)
        {
            using var arc = new Pen(color, radius * 0.07f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, -edge, -edge, edge * 2, edge * 2, -90, 360 * speed);
        }
        g.RotateTransform((float)spin.Angle);
        using var blade = new SolidBrush(Color.FromArgb(215, color));
        for (var i = 0; i < Blades; i++)
        {
            using var path = new GraphicsPath();
            var r = radius * 0.8f;
            path.AddBezier(new PointF(0, 0), new PointF(r * 0.25f, -r * 0.55f), new PointF(r * 0.75f, -r * 0.6f), new PointF(r * 0.95f, -r * 0.22f));
            path.AddBezier(new PointF(r * 0.95f, -r * 0.22f), new PointF(r * 0.65f, -r * 0.12f), new PointF(r * 0.35f, r * 0.04f), new PointF(0, 0));
            g.FillPath(blade, path);
            g.RotateTransform(360f / Blades);
        }
        using var hub = new SolidBrush(Color.FromArgb(16, 20, 28));
        g.FillEllipse(hub, -radius * 0.2f, -radius * 0.2f, radius * 0.4f, radius * 0.4f);
        using var dot = new SolidBrush(color);
        g.FillEllipse(dot, -radius * 0.07f, -radius * 0.07f, radius * 0.14f, radius * 0.14f);
        g.Restore(state);
    }
}
