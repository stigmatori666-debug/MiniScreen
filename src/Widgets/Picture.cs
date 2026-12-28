using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Своя картинка из assets/images, заполняет рамку без искажений.</summary>
public sealed class Picture : IWidget
{
    public string Type => "picture";
    public string Title => "Картинка";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("file", "Файл", "image", ""),
        new("mode", "Как вписать", "select", "fill", new Choice[] { new("fill", "Заполнить рамку"), new("fit", "Целиком (значок, логотип)") }),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var name = Path.GetFileName(c.Str("file", ""));
        var path = Path.Combine(frame.Root, "assets", "images", name);
        var whole = c.Str("mode", "fill") == "fit";
        if (name.Length == 0 || !File.Exists(path))
        {
            // Значка нет на этом компьютере (чужие логотипы в репозиторий не кладём): место остаётся пустым.
            if (whole && name.Length > 0) return;
            using var pen = new Pen(Color.Gray, 2);
            g.DrawRectangle(pen, c.X + 1, c.Y + 1, c.W - 2, c.H - 2);
            using var font = new Font("Segoe UI", 18, GraphicsUnit.Pixel);
            g.DrawString("Выберите файл картинки", font, Brushes.Gray, c.X + 10, c.Y + 10);
            return;
        }
        using var image = Image.FromFile(path);
        var (byWidth, byHeight) = ((float)c.W / image.Width, (float)c.H / image.Height);
        var scale = whole ? Math.Min(byWidth, byHeight) : Math.Max(byWidth, byHeight);
        var w = image.Width * scale;
        var h = image.Height * scale;
        g.DrawImage(image, c.X + (c.W - w) / 2, c.Y + (c.H - h) / 2, w, h);
    }
}
