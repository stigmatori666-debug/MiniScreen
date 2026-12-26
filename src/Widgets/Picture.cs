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
    public IReadOnlyList<Field> Fields { get; } = new Field[] { new("file", "Файл", "image", "") };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var name = Path.GetFileName(c.Str("file", ""));
        var path = Path.Combine(frame.Root, "assets", "images", name);
        if (name.Length == 0 || !File.Exists(path))
        {
            using var pen = new Pen(Color.Gray, 2);
            g.DrawRectangle(pen, c.X + 1, c.Y + 1, c.W - 2, c.H - 2);
            using var font = new Font("Segoe UI", 18, GraphicsUnit.Pixel);
            g.DrawString("Выберите файл картинки", font, Brushes.Gray, c.X + 10, c.Y + 10);
            return;
        }
        using var image = Image.FromFile(path);
        var scale = Math.Max((float)c.W / image.Width, (float)c.H / image.Height);
        var w = image.Width * scale;
        var h = image.Height * scale;
        g.DrawImage(image, c.X + (c.W - w) / 2, c.Y + (c.H - h) / 2, w, h);
    }
}
