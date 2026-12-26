using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MiniScreen.Core;

/// <summary>Общие помощники для элементов.</summary>
public static partial class Paint
{
    public static Color Parse(string hex) => ColorTranslator.FromHtml(hex);

    public static Font Font(float size, bool bold = false) =>
        new("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);

    [GeneratedRegex(@"\{([a-z0-9_.]+)(?::([^}]+))?\}")]
    private static partial Regex Placeholder();

    /// <summary>"CPU {cpu.load:0}%" → "CPU 12%". Нет данных → "—".</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, object> data) =>
        Placeholder().Replace(template, m =>
        {
            if (!data.TryGetValue(m.Groups[1].Value, out var value)) return "—";
            return value is IFormattable f
                ? f.ToString(m.Groups[2].Success ? m.Groups[2].Value : null, CultureInfo.GetCultureInfo("ru-RU"))
                : value.ToString() ?? "";
        });

    public static float Number(Frame frame, string key) =>
        frame.Data.TryGetValue(key, out var v) && v is float f ? f : 0;

    public static void Card(Graphics g, WidgetConfig c)
    {
        using var path = new GraphicsPath();
        const int d = 32;
        var r = new Rectangle(c.X, c.Y, c.W - 1, c.H - 1);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        using var fill = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        g.FillPath(fill, path);
    }
}
