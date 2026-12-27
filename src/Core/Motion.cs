using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace MiniScreen.Core;

/// <summary>
/// Живой фон: два мягких пятна света в цвете темы медленно плывут по экрану, и поднимаются искры.
/// Пятна считаются на маленькой картинке и растягиваются: они размыты, разницы не видно, а стоит это мало.
/// </summary>
public static class Motion
{
    private const int W = 128, H = 75;

    public static void Background(Graphics g, Layout layout, double time)
    {
        var accent = Accent(layout);
        var second = Color.FromArgb(accent.B, accent.R, accent.G); // соседний оттенок из тех же чисел
        var glows = new[]
        {
            (X: W * (0.5 + 0.42 * Math.Sin(time * 0.11)), Y: H * (0.45 + 0.4 * Math.Cos(time * 0.17)), R: 56.0, Color: accent, Power: 0.34),
            (X: W * (0.5 + 0.45 * Math.Cos(time * 0.07 + 2)), Y: H * (0.6 + 0.35 * Math.Sin(time * 0.13 + 1)), R: 48.0, Color: second, Power: 0.26),
        };
        var pixels = new int[W * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                double a = 0, r = 0, gr = 0, b = 0;
                foreach (var glow in glows)
                {
                    var d = 1 - Math.Sqrt((x - glow.X) * (x - glow.X) + (y - glow.Y) * (y - glow.Y)) / glow.R;
                    if (d <= 0) continue;
                    var k = d * d * glow.Power;
                    a += k; r += glow.Color.R * k; gr += glow.Color.G * k; b += glow.Color.B * k;
                }
                if (a > 0) pixels[y * W + x] = Color.FromArgb((int)(255 * Math.Min(1, a)), (int)(r / a), (int)(gr / a), (int)(b / a)).ToArgb();
            }
        using var small = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        var data = small.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        small.UnlockBits(data);
        Stretch(g, small, new Rectangle(0, 0, layout.Width, layout.Height));

        var random = new Random(11);
        using var spark = new SolidBrush(Color.White);
        for (var i = 0; i < 36; i++)
        {
            double speed = 8 + random.NextDouble() * 18, start = random.NextDouble() * layout.Height;
            var y = layout.Height - (start + time * speed) % layout.Height;
            var x = random.NextDouble() * layout.Width + Math.Sin(time * 0.4 + i) * 18;
            var size = (float)(1.5 + random.NextDouble() * 2.5);
            var glow = 0.5 + 0.5 * Math.Sin(time * (0.6 + random.NextDouble()) + i);
            spark.Color = Color.FromArgb((int)(60 + 140 * glow), accent);
            g.FillEllipse(spark, (float)x, (float)y, size, size);
        }
    }

    /// <summary>Растягивает маленькую картинку без тёмной каймы по краям.</summary>
    public static void Stretch(Graphics g, Bitmap small, Rectangle to)
    {
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.Bilinear;
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(small, to, 0, 0, small.Width, small.Height, GraphicsUnit.Pixel, edges);
        g.Restore(state);
    }

    /// <summary>Цвет темы: метка первой карточки или первого элемента с цветом.</summary>
    private static Color Accent(Layout layout)
    {
        var hex = layout.Widgets.Where(w => w.Type == "panel").Concat(layout.Widgets)
            .Select(w => w.Str("color", "")).FirstOrDefault(c => c.Length > 0 && !c.Equals("#ffffff", StringComparison.OrdinalIgnoreCase));
        try { return Paint.Parse(hex ?? "#2dd4bf"); }
        catch (ArgumentException) { return Color.FromArgb(45, 212, 191); }
    }

    /// <summary>Числа не прыгают, а плавно доезжают: часть пути от прошлого показания к новому.</summary>
    public static Dictionary<string, object> Between(IReadOnlyDictionary<string, object> from, IReadOnlyDictionary<string, object> to, double part)
    {
        var eased = (float)(1 - Math.Pow(1 - Math.Clamp(part, 0, 1), 3));
        return to.ToDictionary(v => v.Key, v => v.Value is float now && from.TryGetValue(v.Key, out var old) && old is float before
            ? before + (now - before) * eased : v.Value);
    }
}
