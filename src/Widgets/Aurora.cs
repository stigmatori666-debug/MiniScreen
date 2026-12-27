using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Северное сияние: ленты света и звёзды.</summary>
public sealed class Aurora : IWidget
{
    public string Type => "aurora";
    public string Title => "Северное сияние";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("color1", "Цвет 1", "color", "#14b8a6"),
        new("color2", "Цвет 2", "color", "#6366f1"),
        new("color3", "Цвет 3", "color", "#f59e0b"),
        new("shape", "Форма волн", "number", 0),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var shape = c.Num("shape", 0) + (float)(frame.Time * 0.35);
        var colors = new[]
        {
            Paint.Parse(c.Str("color1", "#14b8a6")),
            Paint.Parse(c.Str("color2", "#6366f1")),
            Paint.Parse(c.Str("color3", "#f59e0b")),
        };

        var random = new Random(7);
        using var star = new SolidBrush(Color.FromArgb(90, 255, 255, 255));
        for (var i = 0; i < 70; i++)
        {
            var size = 1f + (float)random.NextDouble() * 1.6f;
            g.FillEllipse(star, c.X + random.Next(Math.Max(1, c.W)), c.Y + random.Next(Math.Max(1, c.H / 2)), size, size);
        }

        if (frame.Time == 0) { Bands(g, c, colors, shape); return; }
        // В движении ленты рисуются вчетверо меньше и растягиваются: они размыты, а стоит это в разы дешевле.
        using var small = new Bitmap(Math.Max(1, c.W / 4), Math.Max(1, c.H / 4), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var into = Graphics.FromImage(small))
        {
            into.SmoothingMode = SmoothingMode.AntiAlias;
            into.ScaleTransform(small.Width / (float)c.W, small.Height / (float)c.H);
            into.TranslateTransform(-c.X, -c.Y);
            Bands(into, c, colors, shape);
        }
        Motion.Stretch(g, small, new Rectangle(c.X, c.Y, c.W, c.H));
    }

    private static void Bands(Graphics g, WidgetConfig c, Color[] colors, float shape)
    {
        for (var band = 0; band < colors.Length; band++)
        {
            // Несколько полупрозрачных слоёв дают мягкие края.
            for (var layer = 6; layer >= 1; layer--)
            {
                var points = new PointF[17];
                for (var i = 0; i < points.Length; i++)
                {
                    var x = c.X - 90 + (c.W + 180) * i / (float)(points.Length - 1); // концы за краем
                    var wave = Math.Sin(i * 0.42 + band * 2.1 + shape) * 46 + Math.Sin(i * 0.17 - shape * 0.7 + band) * 34;
                    points[i] = new PointF(x, (float)(c.Y + c.H * (0.22 + band * 0.2) + wave));
                }
                using var pen = new Pen(Color.FromArgb(9, colors[band]), layer * 22) { LineJoin = LineJoin.Round };
                g.DrawCurve(pen, points);
            }
        }
    }
}
