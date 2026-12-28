using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniScreen.Widgets;

/// <summary>Вшитые в программу картинки и буквы (src/Widgets/Art) и надписи с мягкой тенью.</summary>
internal static class Art
{
    private static byte[] Bytes(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("art/" + name)
            ?? throw new InvalidOperationException($"в программе нет «{name}»");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Точки картинки: цвета умножены на непрозрачность.</summary>
    public static (int[] Pixels, int Width, int Height) Picture(string name)
    {
        using var file = new MemoryStream(Bytes(name + ".png"));
        using var image = new Bitmap(file);
        var pixels = Pixels(image, PixelFormat.Format32bppArgb);
        for (var i = 0; i < pixels.Length; i++)
        {
            int p = pixels[i], a = p >> 24 & 255;
            pixels[i] = a << 24 | (p >> 16 & 255) * a / 255 << 16 | (p >> 8 & 255) * a / 255 << 8 | (p & 255) * a / 255;
        }
        return (pixels, image.Width, image.Height);
    }

    public static int[] Pixels(Bitmap image, PixelFormat format)
    {
        var pixels = new int[image.Width * image.Height];
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, format);
        for (var y = 0; y < image.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * image.Width, image.Width);
        image.UnlockBits(data);
        return pixels;
    }

    /// <summary>Буквы Inter: ширина и контур, единица — тысячная доля размера.</summary>
    private static readonly Lazy<Dictionary<(string Weight, char Letter), (int Width, string[] Parts)>> Letters = new(() =>
        Encoding.ASCII.GetString(Bytes("letters.txt")).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('|'))
            .ToDictionary(f => (f[0], (char)int.Parse(f[1])), f => (int.Parse(f[2]), f[3].Split(',', StringSplitOptions.RemoveEmptyEntries))));

    /// <summary>Контур надписи: x — левый край, y — линия, на которой стоят буквы.</summary>
    public static GraphicsPath Outline(string text, string weight, float size, float x, float y, float spacing = 0)
    {
        var path = new GraphicsPath(FillMode.Winding);
        var scale = size / 1000;
        foreach (var letter in text)
        {
            if (!Letters.Value.TryGetValue((weight, letter), out var glyph)) glyph = Letters.Value[(weight, '?')];
            var last = PointF.Empty;
            foreach (var part in glyph.Parts)
            {
                if (part[0] == 'Z') { path.CloseFigure(); continue; }
                var n = part[1..].Split(' ').Select(int.Parse).ToArray();
                PointF At(int i) => new(x + n[i] * scale, y + n[i + 1] * scale);
                if (part[0] == 'M') path.StartFigure();
                else if (part[0] == 'L') path.AddLine(last, At(0));
                else path.AddBezier(last, At(0), At(2), At(4));
                last = At(n.Length - 2);
            }
            x += glyph.Width * scale + spacing;
        }
        return path;
    }

    /// <summary>Белая заливка контуров как непрозрачность 0..255.</summary>
    public static byte[] Mask(int width, int height, params GraphicsPath[] paths)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            foreach (var path in paths) g.FillPath(Brushes.White, path);
        }
        return Pixels(bitmap, PixelFormat.Format32bppPArgb).Select(p => (byte)(p >> 24)).ToArray();
    }

    /// <summary>Мягкая тень: три прохода усреднения почти не отличить от настоящего размытия.</summary>
    public static byte[] Blur(byte[] mask, int width, int height, int radius)
    {
        var from = (byte[])mask.Clone();
        var to = new byte[mask.Length];
        void Lines(int count, int length, int next, int step)
        {
            for (var n = 0; n < count; n++)
            {
                var start = n * next;
                var sum = 0;
                for (var i = -radius; i < length; i++)
                {
                    if (i + radius < length) sum += from[start + (i + radius) * step];
                    if (i - radius - 1 >= 0) sum -= from[start + (i - radius - 1) * step];
                    if (i >= 0) to[start + i * step] = (byte)(sum / (2 * radius + 1));
                }
            }
            (from, to) = (to, from);
        }
        for (var pass = 0; pass < 3; pass++)
        {
            Lines(height, width, width, 1);
            Lines(width, height, 1, width);
        }
        return from;
    }
}
