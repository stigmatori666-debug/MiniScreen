using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Круговой индикатор 0..100 с подписью.</summary>
public sealed class Ring : IWidget
{
    public string Type => "ring";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        Paint.Card(g, c);
        var value = Math.Clamp(Paint.Number(frame, c.Str("key", "cpu.load")), 0, 100);
        var size = Math.Min(c.W, c.H) - 40;
        var area = new RectangleF(c.X + (c.W - size) / 2f, c.Y + 14, size, size);
        var thickness = size * 0.09f;

        using var track = new Pen(Color.FromArgb(50, 255, 255, 255), thickness);
        using var arc = new Pen(Paint.Parse(c.Str("color", "#38bdf8")), thickness)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawArc(track, area, 135, 270);
        if (value > 0.5f) g.DrawArc(arc, area, 135, 270 * value / 100);

        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var big = Paint.Font(size * 0.24f, true);
        using var small = Paint.Font(size * 0.1f);
        using var dim = new SolidBrush(Color.FromArgb(200, 255, 255, 255));
        g.DrawString($"{value:0}%", big, Brushes.White, area, center);
        g.DrawString(c.Str("label", "CPU"), small, dim,
            new RectangleF(area.X, area.Y + size * 0.66f, size, size * 0.18f), center);
        g.DrawString(Paint.Fill(c.Str("footer", ""), frame.Data), small, dim,
            new RectangleF(c.X, c.Bottom() - 30, c.W, 26), center);
    }
}

internal static class WidgetConfigExtensions
{
    public static int Bottom(this WidgetConfig c) => c.Y + c.H;
}
