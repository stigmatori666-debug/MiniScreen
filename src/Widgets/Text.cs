using System.Drawing;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Произвольный текст с подстановками: "Сеть {net.down:0.0} МБ/с".</summary>
public sealed class Text : IWidget
{
    public string Type => "text";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        using var font = Paint.Font(c.Num("size", 28), c.Num("bold", 0) > 0);
        using var brush = new SolidBrush(Paint.Parse(c.Str("color", "#ffffff")));
        g.DrawString(Paint.Fill(c.Str("text", "Текст"), frame.Data), font, brush,
            new RectangleF(c.X, c.Y, c.W, c.H));
    }
}
