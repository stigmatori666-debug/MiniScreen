using System.Collections.Generic;
using System.Drawing;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Карточка с заголовком — подложка для значений.</summary>
public sealed class Panel : IWidget
{
    public string Type => "panel";
    public string Title => "Карточка";
    public (int W, int H) DefaultSize => (314, 200);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("label", "Заголовок", "text", "КАРТОЧКА"),
        new("color", "Цвет метки", "color", "#2dd4bf"),
        new("shade", "Затемнение, %", "number", 43),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var shade = (int)(System.Math.Clamp(c.Num("shade", 43), 0, 100) * 2.55f);
        Paint.Card(g, new Rectangle(c.X, c.Y, c.W, c.H), Color.FromArgb(shade, 0, 0, 0));
        var label = c.Str("label", "КАРТОЧКА");
        if (label.Length == 0) return;
        using var accent = new SolidBrush(Paint.Parse(c.Str("color", "#2dd4bf")));
        g.FillRectangle(accent, c.X + 20, c.Y + 22, 5, 22);
        using var font = new Font("Bahnschrift", 24, GraphicsUnit.Pixel);
        g.DrawString(label, font, Brushes.White, c.X + 32, c.Y + 19);
    }
}
