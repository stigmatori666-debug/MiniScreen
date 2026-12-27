using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>
/// Значок производителя процессора или видеокарты. Чужих картинок в программе нет: берётся
/// картинка пользователя (data/icons/cpu.png, gpu.png), значок установленной программы NVIDIA
/// или табличка с названием фирмы.
/// </summary>
public sealed class Badge : IWidget
{
    public string Type => "badge";
    public string Title => "Значок производителя";
    public (int W, int H) DefaultSize => (64, 36);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("data", "Чей значок", "select", "cpu", new Choice[] { new("cpu", "Процессор"), new("gpu", "Видеокарта") }),
    };

    private static readonly ConcurrentDictionary<string, Image?> Images = new();

    public static (string Text, string Color) Vendor(string name) =>
        name.StartsWith("Core", StringComparison.Ordinal) || name.StartsWith("Xeon", StringComparison.Ordinal) ? ("intel", "#0068b5")
        : name.StartsWith("Ryzen", StringComparison.Ordinal) || name.StartsWith("Threadripper", StringComparison.Ordinal) ? ("AMD", "#111111")
        : name.StartsWith("Radeon", StringComparison.Ordinal) ? ("AMD", "#d4232a")
        : name.StartsWith("RTX", StringComparison.Ordinal) || name.StartsWith("GTX", StringComparison.Ordinal) ? ("NVIDIA", "#76b900")
        : ("", "");

    private static Image? Load(string file, string vendor)
    {
        try
        {
            if (File.Exists(file))
            {
                using var stream = new MemoryStream(File.ReadAllBytes(file)); // файл не держим открытым
                using var image = Image.FromStream(stream);
                return new Bitmap(image);
            }
            var app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"NVIDIA Corporation\NVIDIA app\CEF\NVIDIA app.exe");
            if (vendor == "NVIDIA" && File.Exists(app))
            {
                using var icon = Icon.ExtractIcon(app, 0, 128);
                return icon?.ToBitmap();
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"Значок: {e.Message}"); }
        return null;
    }

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var kind = c.Str("data", "cpu") == "gpu" ? "gpu" : "cpu";
        var name = frame.Data.TryGetValue($"{kind}.name", out var n) ? (string)n : "";
        if (name.Length == 0) return;
        var (text, color) = Vendor(name);
        var file = Path.Combine(frame.Root, "data", "icons", kind + ".png");
        if (Images.GetOrAdd(file, f => Load(f, text)) is { } image)
        {
            var scale = Math.Min((float)c.W / image.Width, (float)c.H / image.Height);
            float w = image.Width * scale, h = image.Height * scale;
            g.DrawImage(image, c.X + (c.W - w) / 2, c.Y + (c.H - h) / 2, w, h);
            return;
        }
        if (text.Length == 0) return;
        using var back = new SolidBrush(Paint.Parse(color));
        using (var area = new System.Drawing.Drawing2D.GraphicsPath())
        {
            var d = Math.Min(10, c.H);
            area.AddArc(c.X, c.Y, d, d, 180, 90);
            area.AddArc(c.X + c.W - d, c.Y, d, d, 270, 90);
            area.AddArc(c.X + c.W - d, c.Y + c.H - d, d, d, 0, 90);
            area.AddArc(c.X, c.Y + c.H - d, d, d, 90, 90);
            area.CloseFigure();
            g.FillPath(back, area);
        }
        using var font = new Font("Segoe UI", Math.Max(8, Math.Min(c.H * 0.68f, c.W / (text.Length * 0.68f))), FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, Brushes.White, new RectangleF(c.X, c.Y - 1, c.W, c.H), format);
    }
}
