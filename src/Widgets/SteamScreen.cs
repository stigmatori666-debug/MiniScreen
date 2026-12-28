using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Загрузка игры крупно: обложка, проценты, полоса с бегущим светом, скорость и сколько осталось.</summary>
public sealed class SteamScreen : IWidget, IAnimated
{
    public const string Name = "steam";

    private static readonly object Lock = new();
    private static (string Path, Bitmap? Picture) _back = ("-", null);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WidgetConfig, Shown> Bars = new();
    private sealed class Shown { public float Percent; public double Time; }

    public string Type => Name;
    public string Title => "Загрузка игры (Steam)";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[] { new("color", "Цвет полосы", "color", "#38bdf8") };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var data = frame.Data;
        float? Number(string key) => data.TryGetValue(key, out var v) && v is float f && float.IsFinite(f) ? f : null;
        string Word(string key) => data.TryGetValue(key, out var v) && v is string s ? s : "";
        var color = Paint.Parse(c.Str("color", "#38bdf8"));
        var finished = Word("steam.state") == "done";
        if (finished) color = Color.FromArgb(74, 222, 128);
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        g.ScaleTransform(c.W / 1024f, c.H / 600f);
        lock (Lock)
        {
            Backdrop(g, Word("steam.art"));
            if (Word("steam.state").Length == 0)
            {
                Text(g, "Steam ничего не качает", "SemiBold", 52, 512, 316, Color.FromArgb(206, 214, 230), centre: true);
                g.Restore(state);
                return;
            }
            // Число доезжает плавно, а не прыгает раз в две секунды.
            var want = Number("steam.percent") ?? 0;
            var shown = Bars.GetValue(c, _ => new Shown { Percent = want });
            var delta = frame.Time - shown.Time;
            shown.Time = frame.Time;
            shown.Percent = frame.Time <= 0 || delta is < 0 or > 3 || want < shown.Percent ? want : shown.Percent + (want - shown.Percent) * (1 - MathF.Exp(-(float)delta * 2));

            Text(g, finished ? "Скачано" : "Качается игра", "SemiBold", 30, 62, 92, HeatColor.Mix(color, Color.White, 0.35));
            var name = Word("steam.name");
            var size = 58f;
            while (size > 34 && Width(name, "Bold", size) > 900) size -= 4;
            while (name.Length > 4 && Width(name + "…", "Bold", size) > 900) name = name[..^1].TrimEnd();
            Text(g, name == Word("steam.name") ? name : name + "…", "Bold", size, 60, 160, Color.White);
            var percent = finished ? "Готово" : $"{MathF.Floor(Math.Min(99.9f, shown.Percent)):0}%";
            Text(g, percent, "Bold", finished ? 190 : 250, 52, 396, Color.White);
            if (!finished && Number("steam.speed") is { } speed)
            {
                Text(g, speed.ToString("0", CultureInfo.InvariantCulture), "Bold", 92, 964, 300, Color.White, right: true);
                Text(g, "МБ/с", "Medium", 30, 964, 342, Color.FromArgb(200, 210, 228), right: true);
            }
            Bar(g, color, finished ? 100 : shown.Percent, (float)frame.Time, finished);
            string Gb(float v) => v.ToString(v < 100 ? "0.0" : "0", CultureInfo.InvariantCulture).Replace('.', ',');
            var total = Number("steam.total") ?? 0;
            Text(g, finished ? $"{Gb(total)} ГБ, можно играть" : $"{Gb(Number("steam.done") ?? 0)} из {Gb(total)} ГБ", "SemiBold", 38, 62, 540, Color.FromArgb(226, 232, 244));
            if (!finished && Number("steam.eta") is { } eta)
            {
                var m = (int)MathF.Max(1, eta);
                Text(g, "осталось " + (m < 60 ? $"{m} мин" : $"{m / 60} ч {m % 60} мин"), "SemiBold", 38, 964, 540, Color.White, right: true);
            }
        }
        g.Restore(state);
    }

    /// <summary>Обложка притушена; считается один раз на игру.</summary>
    private static void Backdrop(Graphics g, string path)
    {
        if (path != _back.Path)
        {
            _back.Picture?.Dispose();
            var picture = new Bitmap(1024, 600, PixelFormat.Format32bppPArgb);
            using (var p = Graphics.FromImage(picture))
            {
                var all = new Rectangle(0, 0, 1024, 600);
                using (var fill = new LinearGradientBrush(all, Color.FromArgb(9, 16, 32), Color.FromArgb(14, 30, 52), 55f)) p.FillRectangle(fill, all);
                if (path.Length > 0 && File.Exists(path))
                    try
                    {
                        using var art = Image.FromFile(path);
                        var scale = Math.Max(1024f / art.Width, 600f / art.Height);
                        p.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        p.DrawImage(art, new RectangleF((1024 - art.Width * scale) / 2, (600 - art.Height * scale) / 2, art.Width * scale, art.Height * scale));
                        using var dim = new LinearGradientBrush(all, Color.FromArgb(150, 4, 7, 14), Color.FromArgb(235, 4, 7, 14), 90f);
                        p.FillRectangle(dim, all);
                    }
                    catch (Exception e) when (e is OutOfMemoryException or ArgumentException or IOException) { Console.Error.WriteLine($"Обложка: {e.Message}"); }
            }
            _back = (path, picture);
        }
        var mode = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_back.Picture!, new Rectangle(0, 0, 1024, 600), 0, 0, 1024, 600, GraphicsUnit.Pixel);
        g.InterpolationMode = mode;
    }

    private static void Bar(Graphics g, Color color, float percent, float time, bool finished)
    {
        const float x = 62, y = 438, wide = 902, tall = 44;
        using var track = Round(x, y, wide, tall);
        using (var empty = new SolidBrush(Color.FromArgb(46, 255, 255, 255))) g.FillPath(empty, track);
        var filled = Math.Max(tall, wide * Math.Clamp(percent, 0, 100) / 100);
        using var path = Round(x, y, filled, tall);
        for (var i = 3; i >= 1; i--) // свечение вокруг
        {
            using var halo = Round(x - i * 4, y - i * 4, filled + i * 8, tall + i * 8);
            using var soft = new SolidBrush(Color.FromArgb(22, color));
            g.FillPath(soft, halo);
        }
        using (var fill = new LinearGradientBrush(new RectangleF(x - 1, y, filled + 2, tall), HeatColor.Mix(color, Color.FromArgb(30, 40, 90), 0.45), HeatColor.Mix(color, Color.White, 0.25), 0f))
            g.FillPath(fill, path);
        if (finished) return;
        var state = g.Save();
        g.SetClip(path, CombineMode.Intersect);
        for (var i = 0; i < 6; i++) // бегущие полоски света
        {
            var at = x + (time * 120 + i * 190) % (wide + 200) - 100;
            using var light = new SolidBrush(Color.FromArgb(52, 255, 255, 255));
            g.FillPolygon(light, new PointF[] { new(at, y + tall), new(at + 26, y), new(at + 74, y), new(at + 48, y + tall) });
        }
        g.Restore(state);
    }

    private static GraphicsPath Round(float x, float y, float w, float h)
    {
        var path = new GraphicsPath();
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + Math.Max(0, w - h), y, h, h, 270, 180);
        path.CloseFigure();
        return path;
    }

    private static float Width(string text, string weight, float size)
    {
        if (text.Length == 0) return 0;
        using var path = Art.Outline(text, weight, size, 0, 0);
        return path.GetBounds().Right;
    }

    private static void Text(Graphics g, string text, string weight, float size, float x, float y, Color color, bool centre = false, bool right = false)
    {
        if (text.Length == 0) return;
        using var path = Art.Outline(text, weight, size, 0, 0, size * -0.012f);
        var box = path.GetBounds();
        if (centre) x -= box.X + box.Width / 2;
        if (right) x -= box.Right;
        var state = g.Save();
        g.TranslateTransform(x, y);
        using (var shade = new Pen(Color.FromArgb(90, 0, 0, 0), size * 0.06f + 3) { LineJoin = LineJoin.Round }) g.DrawPath(shade, path);
        using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        g.Restore(state);
    }
}
