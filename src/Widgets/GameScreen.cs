using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Общее для игрового экрана: обложка, надписи, цвета.</summary>
internal static class GameArt
{
    public static readonly Color Accent = Color.FromArgb(196, 165, 255), Dim = Color.FromArgb(190, 186, 210);

    /// <summary>Обложка на весь прямоугольник без искажений; без файла — спокойный фиолетовый свет.</summary>
    public static Bitmap Cover(string path, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        var area = new Rectangle(0, 0, width, height);
        using (var back = new LinearGradientBrush(area, Color.FromArgb(34, 22, 66), Color.FromArgb(6, 5, 14), 65f))
            g.FillRectangle(back, area);
        if (path.Length == 0 || !File.Exists(path)) return bitmap;
        try
        {
            using var image = new Bitmap(path);
            var scale = Math.Max((float)width / image.Width, (float)height / image.Height);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, (width - image.Width * scale) / 2, (height - image.Height * scale) / 2, image.Width * scale, image.Height * scale);
        }
        catch (Exception e) when (e is ArgumentException or IOException or System.Runtime.InteropServices.ExternalException) { }
        return bitmap;
    }

    /// <summary>Надпись с тенью. align: 0 — от левого края, 0.5 — по центру, 1 — от правого. Отвечает шириной.</summary>
    public static float Words(Graphics g, string text, float size, float x, float baseline, Color color,
        string weight = "SemiBold", float align = 0, float most = 2000)
    {
        if (text.Length == 0) return 0;
        using var probe = Art.Outline(text, weight, size, 0, 0);
        var width = probe.GetBounds().Width;
        if (width > most) (size, width) = (size * most / width, most);
        var left = x - width * align;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var off = Math.Max(1.5f, size / 30);
        using (var shadow = Art.Outline(text, weight, size, left + off / 2, baseline + off))
        using (var black = new SolidBrush(Color.FromArgb(color.A * 3 / 5, 0, 0, 0)))
            g.FillPath(black, shadow);
        using (var path = Art.Outline(text, weight, size, left, baseline))
        using (var brush = new SolidBrush(color))
            g.FillPath(brush, path);
        g.Restore(state);
        return width;
    }

    /// <summary>Логотип игры, если есть, иначе название буквами. box — место под него, прижим влево вниз.</summary>
    public static void Title(Graphics g, string title, string logo, RectangleF box)
    {
        if (logo.Length > 0 && File.Exists(logo))
        {
            try
            {
                using var image = new Bitmap(logo);
                var scale = Math.Min(box.Width / image.Width, box.Height / image.Height);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(image, box.X, box.Bottom - image.Height * scale, image.Width * scale, image.Height * scale);
                return;
            }
            catch (Exception e) when (e is ArgumentException or IOException or System.Runtime.InteropServices.ExternalException) { }
        }
        Words(g, title, Math.Min(box.Height * 0.8f, 84), box.X, box.Bottom - box.Height * 0.12f, Color.White, "Bold", most: box.Width);
    }

    public static string Str(IReadOnlyDictionary<string, object> data, string key) => data.TryGetValue(key, out var v) && v is string s ? s : "";
}

/// <summary>Затемнённая обложка текущей игры и её название: фон игрового экрана.</summary>
public sealed class GameBackdrop : IWidget
{
    private static (string Key, Bitmap Picture)? _ready;
    private static readonly object Lock = new();

    public string Type => "gameart";
    public string Title => "Обложка игры";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[] { new("shade", "Затемнение, %", "number", 62) };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var (hero, title, logo) = (GameArt.Str(frame.Data, "game.hero"), GameArt.Str(frame.Data, "game.title"), GameArt.Str(frame.Data, "game.logo"));
        var shade = (int)Math.Clamp(c.Num("shade", 62), 0, 100);
        var key = $"{hero}|{title}|{logo}|{c.W}x{c.H}|{shade}";
        lock (Lock)
        {
            // Обложка не меняется всю игру: рисуем один раз и дальше только копируем.
            if (_ready?.Key != key)
            {
                _ready?.Picture.Dispose();
                var picture = GameArt.Cover(hero, c.W, c.H);
                using (var into = Graphics.FromImage(picture))
                {
                    using var dark = new SolidBrush(Color.FromArgb(shade * 255 / 100, 5, 4, 12));
                    into.FillRectangle(dark, 0, 0, c.W, c.H);
                    GameArt.Title(into, title.Length > 0 ? title : "Игровой режим", logo, new RectangleF(32, 14, c.W * 0.52f, 82));
                }
                _ready = (key, picture);
            }
            g.InterpolationMode = InterpolationMode.NearestNeighbor; // один к одному: сглаживать нечего
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_ready.Value.Picture, new Rectangle(c.X, c.Y, c.W, c.H), 0, 0, c.W, c.H, GraphicsUnit.Pixel);
        }
    }
}

/// <summary>Узкая полоса «что делает Claude»; когда нужно «Да», крупная карточка поверх нижней части экрана.</summary>
public sealed class ClaudeBar : IWidget
{
    public string Type => "claudebar";
    public string Title => "Полоса Claude";
    public (int W, int H) DefaultSize => (1024, 62);
    public IReadOnlyList<Field> Fields { get; } = Array.Empty<Field>();

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var state = GameArt.Str(frame.Data, "claude.state");
        if (state.Length == 0) return;
        var text = GameArt.Str(frame.Data, "claude.task");
        var detail = GameArt.Str(frame.Data, "claude.detail");
        var (step, total) = ((int)(frame.Data.GetValueOrDefault("claude.step") as float? ?? 0), (int)(frame.Data.GetValueOrDefault("claude.total") as float? ?? 0));
        g.ResetClip();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (state == "waiting")
        {
            var card = new Rectangle(c.X + 20, c.Y + c.H - 262, c.W - 40, 250);
            Paint.Card(g, Rectangle.Inflate(card, 4, 4), Color.FromArgb(255, 251, 191, 36));
            Paint.Card(g, card, Color.FromArgb(252, 24, 17, 6));
            var middle = card.X + card.Width / 2f;
            GameArt.Words(g, "Claude ждёт ваше «Да»", 72, middle, card.Y + 112, Color.FromArgb(255, 209, 80), "Bold", 0.5f, card.Width - 60);
            GameArt.Words(g, text, 40, middle, card.Y + 180, Color.White, "SemiBold", 0.5f, card.Width - 60);
            GameArt.Words(g, detail, 28, middle, card.Y + 224, GameArt.Dim, "Medium", 0.5f, card.Width - 60);
            return;
        }
        using (var back = new SolidBrush(Color.FromArgb(225, 14, 11, 26))) g.FillRectangle(back, c.X, c.Y, c.W, c.H);
        if (state == "done") text = "Готово: " + text;
        var progress = total > 0 ? Math.Clamp((float)step / total, 0, 1) : 0;
        using (var line = new SolidBrush(GameArt.Accent)) g.FillRectangle(line, c.X, c.Y, c.W * progress, 4);
        var baseline = c.Y + c.H / 2f + 11;
        var name = GameArt.Words(g, "Claude", 28, c.X + 24, baseline, GameArt.Accent, "Bold");
        var right = total > 0 ? GameArt.Words(g, $"{step} из {total}", 28, c.X + c.W - 24, baseline, GameArt.Dim, align: 1) : 0;
        GameArt.Words(g, text, 28, c.X + 24 + name + 20, baseline, Color.White, "Medium", most: c.W - name - right - 96);
    }
}
