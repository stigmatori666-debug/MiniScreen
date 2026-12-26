using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Фон в духе ретро-неона: закатное солнце и уходящая вдаль сетка.</summary>
public sealed class NeonGrid : IWidget
{
    public string Type => "neongrid";
    public string Title => "Неоновая сетка";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("line", "Цвет сетки", "color", "#d946ef"), new("sun", "Цвет солнца", "color", "#fb7185"),
        new("horizon", "Горизонт, %", "number", 62),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var horizon = c.Y + c.H * Math.Clamp(c.Num("horizon", 62), 10, 90) / 100;
        var sun = Paint.Parse(c.Str("sun", "#fb7185"));
        var radius = c.W * 0.16f;
        using (var glow = new LinearGradientBrush(new RectangleF(c.X, horizon - radius - 1, c.W, radius + 2),
                   Color.FromArgb(150, sun), Color.FromArgb(20, sun), 90f))
            g.FillPie(glow, c.X + c.W / 2f - radius, horizon - radius, radius * 2, radius * 2, 180, 180);

        var line = Paint.Parse(c.Str("line", "#d946ef"));
        using var soft = new Pen(Color.FromArgb(40, line), 6);
        using var sharp = new Pen(Color.FromArgb(150, line), 1.5f);
        foreach (var pen in new[] { soft, sharp })
        {
            g.DrawLine(pen, c.X, horizon, c.X + c.W, horizon);
            for (var i = 1; i <= 9; i++)
            {
                var y = horizon + (c.Y + c.H - horizon) * (float)Math.Pow(i / 9.0, 2);
                g.DrawLine(pen, c.X, y, c.X + c.W, y);
            }
            for (var i = -12; i <= 12; i++)
                g.DrawLine(pen, c.X + c.W / 2f + i * 22, horizon, c.X + c.W / 2f + i * 150, c.Y + c.H);
        }
    }
}
