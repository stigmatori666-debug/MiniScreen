using System.Collections.Generic;
using System.Drawing;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Неподвижная надпись.</summary>
public sealed class Text : IWidget
{
    public string Type => "text";
    public string Title => "Надпись";
    public (int W, int H) DefaultSize => (300, 60);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("text", "Текст", "text", "Надпись"),
        new("size", "Размер", "number", 28),
        new("color", "Цвет", "color", "#ffffff"),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        using var font = new Font("Bahnschrift", System.Math.Clamp(c.Num("size", 28), 6, 300), GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Paint.Parse(c.Str("color", "#ffffff")));
        g.DrawString(c.Str("text", "Надпись"), font, brush, new RectangleF(c.X, c.Y, c.W, c.H));
    }
}
