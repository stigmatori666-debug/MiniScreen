using System.Drawing;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Пустая карточка с заголовком — подложка для значений.</summary>
public sealed class Panel : IWidget
{
    public string Type => "panel";

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        Paint.Card(g, c);
        using var accent = new SolidBrush(Paint.Parse(c.Str("color", "#2dd4bf")));
        g.FillRectangle(accent, c.X + 20, c.Y + 22, 5, 22);
        using var font = new Font("Bahnschrift", 24, GraphicsUnit.Pixel);
        g.DrawString(c.Str("label", ""), font, Brushes.White, c.X + 32, c.Y + 19);
    }
}
