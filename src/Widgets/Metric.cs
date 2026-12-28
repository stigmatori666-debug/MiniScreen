using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Показатель с подписью снизу и мягкой тенью: читается поверх движущегося фона.</summary>
public sealed class Metric : IWidget
{
    private const int Pad = 12;
    private static readonly Dictionary<(string, string, int, int, int), Bitmap> Ready = new();

    public string Type => "metric";
    public string Title => "Показатель с подписью";
    public (int W, int H) DefaultSize => (150, 46);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("data", "Что показывать", "select", "Cpu_Temp",
            DataCatalog.Items.Where(i => i.Available).Select(i => new Choice(i.Key, i.Title)).ToList()),
        new("label", "Подпись", "text", ""),
        new("size", "Размер", "number", 24),
        new("color", "Цвет", "color", "#ffffff"),
    };

    private static string Number(IReadOnlyDictionary<string, object> data, string key, string format, string unit, float scale = 1) =>
        data.TryGetValue(key, out var v) && v is float f ? (f * scale).ToString(format, CultureInfo.InvariantCulture).Replace('.', ',') + unit : "–";

    /// <summary>По-русски и с единицами; чего здесь нет, берётся из общего списка как есть.</summary>
    public static string Text(string key, IReadOnlyDictionary<string, object> data) => key switch
    {
        "Cpu_Clock" => Number(data, "cpu.clock", "0.0", " ГГц", 0.001f),
        "Gpu_Clock" => Number(data, "gpu.clock", "0.0", " ГГц", 0.001f),
        "Cpu_Power" => Number(data, "cpu.power", "0", " Вт"),
        "Gpu_Power" => Number(data, "gpu.power", "0", " Вт"),
        "Cpu_Temp" => Number(data, "cpu.temp", "0", "°"),
        "GPU_Temp" => Number(data, "gpu.temp", "0", "°"),
        "Ram_Temp" => Number(data, "ram.temp", "0", "°"),
        "Gpu_Hotspot" => Number(data, "gpu.hotspot", "0", "°"),
        "Gpu_Mem_Temp" => Number(data, "gpu.memtemp", "0", "°"),
        "Vram_Used" => Number(data, "gpu.vram.used", "0.0", " ГБ"),
        "Memory_Used" => $"{Number(data, "ram.used", "0.0", "")} из {Number(data, "ram.total", "0", "")} ГБ",
        "Net_Down" => Number(data, "net.down", "0.0", " МБ/с"),
        "Net_Up" => Number(data, "net.up", "0.0", " МБ/с"),
        "Fps" => data.TryGetValue("game.fps", out var fps) && fps is float and >= 1 ? Number(data, "game.fps", "0", "") : "–",
        "time" => DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture),
        // Полное имя есть не у всех карт: «RTX …» дополняем до привычного.
        "Gpu_Name" when data.TryGetValue("gpu.name", out var name) && name is string s =>
            s.Replace("NVIDIA ", "") is var card && card.StartsWith("RTX") ? "GeForce " + card : card,
        _ => DataCatalog.Items.FirstOrDefault(i => i.Key == key)?.Text(data).Replace("--", "–").Replace("℃", "°") ?? throw new ArgumentException($"нет значения «{key}»"),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var text = Text(c.Str("data", "Cpu_Temp"), frame.Data);
        var size = (int)Math.Clamp(c.Num("size", 24), 8, 300);
        var color = Paint.Parse(c.Str("color", "#ffffff"));
        var key = (text, c.Str("label", ""), size, color.ToArgb(), c.W);
        lock (Ready)
        {
            if (!Ready.TryGetValue(key, out var picture))
            {
                // Показания меняются раз в секунду: старые надписи не копим.
                if (Ready.Count > 300) { foreach (var old in Ready.Values) old.Dispose(); Ready.Clear(); }
                Ready[key] = picture = Make(text, key.Item2, size, color, c.W);
            }
            var state = g.Save();
            g.ResetClip(); // тень чуть шире рамки
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(picture, new Rectangle(c.X - Pad, c.Y - Pad, picture.Width, picture.Height), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel);
            g.Restore(state);
        }
    }

    private static Bitmap Make(string text, string label, int size, Color color, int width)
    {
        var small = Math.Max(14, size * 0.56f);
        if (label.Length == 0) small = 0;
        var (w, h) = (width + 2 * Pad, (int)(size * 1.1f + small * 1.35f) + 2 * Pad);
        using var value = Art.Outline(text, "SemiBold", size, Pad, Pad + size * 0.82f);
        using var name = Art.Outline(label, "Medium", small > 0 ? 14 * Math.Max(1, small / 16) : 14, Pad, Pad + size * 0.82f + small + 3);
        var shade = Art.Blur(Art.Mask(w, h, value, name), w, h, 2);
        var pixels = shade.Select(a => Math.Min(230, a * 2) << 24).ToArray();
        var bitmap = Sprites.FromPixels(pixels, w, h);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var bright = new SolidBrush(color);
        using var dim = new SolidBrush(Color.FromArgb(217, 211, 234));
        g.FillPath(bright, value);
        g.FillPath(dim, name);
        return bitmap;
    }
}
