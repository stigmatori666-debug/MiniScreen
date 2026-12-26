using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>График значения за последние две минуты.</summary>
public sealed class Graph : IWidget
{
    public string Type => "graph";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        Paint.Card(g, c);
        using var font = Paint.Font(18);
        g.DrawString(Paint.Fill(c.Str("label", ""), frame.Data), font, Brushes.White, c.X + 14, c.Y + 8);

        if (!frame.History.TryGetValue(c.Str("key", "cpu.load"), out var values) || values.Length < 2) return;
        var max = c.Num("max", 0);
        if (max <= 0) max = Math.Max(1, values.Max() * 1.2f); // автомасштаб

        float left = c.X + 14, width = c.W - 28, bottom = c.Y + c.H - 12, height = c.H - 48;
        var points = values.Select((v, i) => new PointF(
            left + width * i / (values.Length - 1),
            bottom - height * Math.Clamp(v / max, 0, 1))).ToArray();

        var color = Paint.Parse(c.Str("color", "#a78bfa"));
        using var area = new GraphicsPath();
        area.AddLines(points);
        area.AddLine(points[^1], new PointF(points[^1].X, bottom));
        area.AddLine(new PointF(points[^1].X, bottom), new PointF(left, bottom));
        using var fill = new SolidBrush(Color.FromArgb(60, color));
        using var line = new Pen(color, 2.5f) { LineJoin = LineJoin.Round };
        g.FillPath(fill, area);
        g.DrawLines(line, points);
    }
}
