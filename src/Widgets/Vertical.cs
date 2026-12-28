using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Экран, стоящий боком (600×1024): часы, два кольца температур, память и строка о Claude или Steam.</summary>
public sealed class Vertical : IWidget, IAnimated
{
    public const string Name = "vertical";
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WidgetConfig, Shown> Rings = new();
    private sealed class Shown { public float Cpu, Gpu; public double Time; }

    public string Type => Name;
    public string Title => "Вертикальный экран";
    public (int W, int H) DefaultSize => (600, 1024);
    public IReadOnlyList<Field> Fields { get; } = Array.Empty<Field>();

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var data = frame.Data;
        float? Number(string key) => data.TryGetValue(key, out var v) && v is float f && float.IsFinite(f) ? f : null;
        string Word(string key) => data.TryGetValue(key, out var v) && v is string s ? s : "";
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        g.ScaleTransform(c.W / 600f, c.H / 1024f);

        var now = DateTime.Now;
        Text(g, now.ToString("HH:mm"), "Bold", 170, 300, 170, Color.White);
        var date = now.ToString("dddd, d MMMM", Russian);
        Text(g, char.ToUpper(date[0], Russian) + date[1..], "Medium", 34, 300, 226, Color.FromArgb(178, 190, 214));

        // Кольца доезжают до нового значения плавно.
        var (cpu, gpu) = (Number("cpu.temp"), Number("gpu.temp"));
        var shown = Rings.GetValue(c, _ => new Shown { Cpu = cpu ?? 0, Gpu = gpu ?? 0 });
        var delta = frame.Time - shown.Time;
        var k = frame.Time <= 0 || delta is < 0 or > 3 ? 1 : 1 - MathF.Exp(-(float)delta * 2.5f);
        shown.Time = frame.Time;
        shown.Cpu += ((cpu ?? 0) - shown.Cpu) * k;
        shown.Gpu += ((gpu ?? 0) - shown.Gpu) * k;

        Ring(g, 420, "Процессор", cpu is null ? null : shown.Cpu, Number("cpu.load"), (float)frame.Time);
        Ring(g, 716, "Видеокарта", gpu is null ? null : shown.Gpu, Number("gpu.load"), (float)frame.Time);

        var note = Word("steam.state") switch
        {
            "done" => "Steam: игра скачана",
            "loading" => $"Steam качает: {MathF.Floor(Number("steam.percent") ?? 0):0}%",
            _ => Word("claude.state") switch
            {
                "ask" => "Claude ждёт вашего «Да»",
                "work" => "Claude работает" + (Number("claude.step") is { } step && Number("claude.total") is { } all ? $": шаг {step:0} из {all:0}" : ""),
                "done" => "Claude закончил",
                _ => "",
            },
        };
        var accent = Word("claude.state") == "ask" && Word("steam.state").Length == 0 ? Color.FromArgb(255, 170, 40) : Color.FromArgb(125, 160, 255);
        var load = Number("ram.load");
        var top = note.Length > 0 ? 890 : 925;
        if (load is { } ram)
        {
            Text(g, "Память", "Medium", 30, 48, top, Color.FromArgb(178, 190, 214), Side.Left);
            Text(g, $"{ram:0}%", "Bold", 32, 552, top, Color.White, Side.Right);
            Pill(g, 48, top + 18, 504, 18, Color.FromArgb(46, 255, 255, 255));
            Pill(g, 48, top + 18, Math.Max(18, 504 * Math.Clamp(ram, 0, 100) / 100), 18, Color.FromArgb(167, 139, 250));
        }
        if (note.Length > 0)
        {
            Pill(g, 30, 944, 540, 60, Color.FromArgb(48, accent));
            Text(g, note, "SemiBold", 30, 300, 985, HeatColor.Mix(accent, Color.White, 0.55));
        }
        g.Restore(state);
    }

    private static void Ring(Graphics g, float middle, string title, float? temp, float? load, float time)
    {
        var color = temp is not { } t ? Color.FromArgb(100, 116, 139)
            : t < 62 ? HeatColor.Mix(Color.FromArgb(34, 210, 100), Color.FromArgb(250, 204, 21), Math.Clamp((t - 45) / 17, 0, 1))
            : HeatColor.Mix(Color.FromArgb(250, 204, 21), Color.FromArgb(255, 45, 55), Math.Clamp((t - 62) / 18, 0, 1));
        var box = new RectangleF(170, middle - 130, 260, 260);
        using (var track = new Pen(Color.FromArgb(38, 255, 255, 255), 22)) g.DrawArc(track, box, 135, 270);
        var sweep = 270 * Math.Clamp((temp ?? 0) / 100, 0.01f, 1);
        var breath = 0.5f + 0.5f * MathF.Sin(time * 2);
        for (var i = 3; i >= 1; i--)
        {
            using var halo = new Pen(Color.FromArgb((int)(14 + 14 * breath), color), 22 + i * 12) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(halo, box, 135, sweep);
        }
        using (var arc = new Pen(color, 22) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(arc, box, 135, sweep);
        Text(g, temp is { } value ? $"{value:0}°" : "—", "Bold", 96, 300, middle + 24, Color.White);
        Text(g, load is { } l ? $"загрузка {l:0}%" : "", "Medium", 24, 300, middle + 66, Color.FromArgb(178, 190, 214));
        Text(g, title, "SemiBold", 30, 300, middle + 126, HeatColor.Mix(color, Color.White, 0.4));
    }

    private static void Pill(Graphics g, float x, float y, float w, float h, Color color)
    {
        using var path = new GraphicsPath();
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + w - h, y, h, h, 270, 180);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private enum Side { Middle, Left, Right }

    private static void Text(Graphics g, string text, string weight, float size, float x, float y, Color color, Side side = Side.Middle)
    {
        if (text.Length == 0) return;
        using var path = Art.Outline(text, weight, size, 0, 0, size * -0.012f);
        var box = path.GetBounds();
        x -= side switch { Side.Middle => box.X + box.Width / 2, Side.Right => box.Right, _ => 0 };
        var state = g.Save();
        g.TranslateTransform(x, y);
        using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        g.Restore(state);
    }
}
