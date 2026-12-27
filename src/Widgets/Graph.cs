using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>График за последние две минуты. Рисует компьютер; в своей теме экрана остаётся неподвижным.</summary>
public sealed class Graph : IScreenMoving
{
    public string Type => "graph";
    public string Title => "График";
    public (int W, int H) DefaultSize => (480, 200);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("data", "Что показывать", "select", "cpu.temp", History.Keys.Select(k => new Choice(k.Key, k.Title)).ToList()),
        new("color", "Цвет", "color", "#2dd4bf"),
        new("max", "Верх шкалы (0 — подбирать)", "number", 100),
    };

    public IEnumerable<ScreenItem> Moving(WidgetConfig c, Frame frame)
    {
        var values = frame.History?.GetValueOrDefault(c.Str("data", "cpu.temp")) ?? Array.Empty<float>();
        var top = Top(c, values);
        yield return ScreenItem.Graph(new Rectangle(c.X, c.Y, c.W, c.H), Paint.Parse(c.Str("color", "#2dd4bf")),
            values.Select(v => v / top).ToArray());
    }

    private static float Top(WidgetConfig c, float[] values)
    {
        var top = c.Num("max", 100);
        return top > 0 ? top : Math.Max(1, values.DefaultIfEmpty(1).Max() * 1.15f);
    }

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var values = frame.History?.GetValueOrDefault(c.Str("data", "cpu.temp")) ?? Array.Empty<float>();
        using var back = new SolidBrush(Color.FromArgb(45, 70, 80, 95));
        g.FillRectangle(back, c.X, c.Y, c.W, c.H);
        using var grid = new Pen(Color.FromArgb(60, 255, 255, 255), 1);
        for (var i = 1; i < 4; i++) g.DrawLine(grid, c.X, c.Y + c.H * i / 4, c.X + c.W, c.Y + c.H * i / 4);

        var top = Top(c, values);
        var color = Paint.Parse(c.Str("color", "#2dd4bf"));
        if (values.Length > 1 && !frame.ScreenMoves)
        {
            // Свежее значение всегда у правого края, старое уезжает влево.
            var step = (float)c.W / (History.Length - 1);
            var points = values.Select((v, i) => new PointF(c.X + c.W - (values.Length - 1 - i) * step,
                c.Y + c.H - Math.Clamp(v / top, 0, 1) * (c.H - 4))).ToArray();
            using var fill = new SolidBrush(Color.FromArgb(55, color));
            g.FillPolygon(fill, points.Append(new PointF(points[^1].X, c.Y + c.H))
                .Append(new PointF(points[0].X, c.Y + c.H)).ToArray());
            using var line = new Pen(color, 3);
            g.DrawLines(line, points);
        }
        using var font = new Font("Bahnschrift", 18, GraphicsUnit.Pixel);
        using var grey = new SolidBrush(Color.FromArgb(170, 190, 200));
        g.DrawString(top.ToString("0", CultureInfo.InvariantCulture), font, grey, c.X + 4, c.Y + 3);
    }
}
