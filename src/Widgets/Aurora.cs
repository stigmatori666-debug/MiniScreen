using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Живой фон: медленно плывущие ленты света и редкие звёзды.</summary>
public sealed class Aurora : IWidget
{
    public string Type => "aurora";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var time = (DateTime.Now.TimeOfDay.TotalSeconds % 3600) * c.Num("speed", 0.06f);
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
            g.FillEllipse(star, c.X + random.Next(c.W), c.Y + random.Next(c.H / 2), size, size);
        }

        for (var band = 0; band < colors.Length; band++)
        {
            // Каждая лента — несколько полупрозрачных слоёв, так края получаются мягкими.
            for (var layer = 6; layer >= 1; layer--)
            {
                var points = new PointF[17];
                for (var i = 0; i < points.Length; i++)
                {
                    var x = c.X - 90 + (c.W + 180) * i / (float)(points.Length - 1); // концы лент за краем экрана
                    var wave = Math.Sin(i * 0.42 + band * 2.1 + time) * 46 + Math.Sin(i * 0.17 - time * 0.7 + band) * 34;
                    points[i] = new PointF(x, (float)(c.Y + c.H * (0.22 + band * 0.2) + wave));
                }
                using var pen = new Pen(Color.FromArgb(9, colors[band]), layer * 22) { LineJoin = LineJoin.Round };
                g.DrawCurve(pen, points);
            }
        }
    }
}
