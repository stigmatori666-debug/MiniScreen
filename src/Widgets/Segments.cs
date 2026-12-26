using System;
using System.Drawing;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Плитка: крупное число и шкала из делений, цвет краснеет на высокой нагрузке.</summary>
public sealed class Segments : IWidget
{
    public string Type => "segments";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        Paint.Card(g, c);
        var value = Math.Clamp(Paint.Number(frame, c.Str("key", "cpu.load")), 0, 100);
        var color = Paint.Parse(c.Str("color", "#2dd4bf"));

        using var accent = new SolidBrush(color);
        g.FillRectangle(accent, c.X + 20, c.Y + 22, 5, 22);
        using var label = new Font("Bahnschrift", 24, GraphicsUnit.Pixel);
        g.DrawString(c.Str("label", "CPU"), label, Brushes.White, c.X + 32, c.Y + 19);

        using var big = new Font("Bahnschrift", c.H * 0.4f, GraphicsUnit.Pixel);
        using var unit = new Font("Bahnschrift", c.H * 0.15f, GraphicsUnit.Pixel);
        var number = $"{value:0}";
        var width = g.MeasureString(number, big, c.W, StringFormat.GenericTypographic).Width;
        g.DrawString(number, big, Brushes.White, c.X + 20, c.Y + c.H * 0.27f, StringFormat.GenericTypographic);
        g.DrawString("%", unit, accent, c.X + 26 + width, c.Y + c.H * 0.47f, StringFormat.GenericTypographic);

        const int count = 28;
        var step = (c.W - 40) / (float)count;
        var lit = (int)Math.Round(value / 100 * count);
        using var off = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
        using var hot = new SolidBrush(Paint.Parse("#fb7185"));
        for (var i = 0; i < count; i++)
        {
            var brush = i >= lit ? off : i >= count * 0.82 ? hot : accent;
            g.FillRectangle(brush, c.X + 20 + i * step, c.Y + c.H - 62, step - 3, 18);
        }

        using var small = new Font("Segoe UI", 17, GraphicsUnit.Pixel);
        using var dim = new SolidBrush(Color.FromArgb(190, 255, 255, 255));
        g.DrawString(Paint.Fill(c.Str("footer", ""), frame.Data), small, dim, c.X + 18, c.Y + c.H - 34);
    }
}
