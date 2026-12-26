using System;
using System.Drawing;
using System.Globalization;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

public sealed class Clock : IWidget
{
    public string Type => "clock";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var now = DateTime.Now;
        using var big = new Font(c.Str("font", "Segoe UI"), c.H * 0.66f, GraphicsUnit.Pixel);
        using var small = Paint.Font(c.H * 0.18f);
        using var brush = new SolidBrush(Paint.Parse(c.Str("color", "#ffffff")));
        g.DrawString(now.ToString(c.Str("format", "HH:mm:ss")), big, brush, c.X, c.Y);
        g.DrawString(now.ToString("dddd, d MMMM", CultureInfo.GetCultureInfo("ru-RU")), small, brush,
            c.X + c.H * 0.08f, c.Y + c.H * 0.74f);
    }
}
