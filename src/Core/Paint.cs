using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;

namespace MiniScreen.Core;

/// <summary>Общие помощники для элементов.</summary>
public static class Paint
{
    public static Color Parse(string hex) => ColorTranslator.FromHtml(hex);

    /// <summary>Цвет в записи файла темы.</summary>
    public static string ThemeColor(string hex)
    {
        var c = Parse(hex);
        return $"r={c.R},g={c.G},b={c.B},a=255";
    }

    /// <summary>Шрифт живых значений берём из установленного PC Monitor (путь можно задать MINIPC_FONT).</summary>
    public static readonly string FontPath = Environment.GetEnvironmentVariable("MINIPC_FONT") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        @"Downloads\PCMonitor_V2.25\PCMonitor_V2.25\fonts\Oswald-DemiBold.ttf");

    private static readonly Lazy<PrivateFontCollection> LiveFonts = new(() =>
    {
        var fonts = new PrivateFontCollection();
        if (File.Exists(FontPath)) fonts.AddFontFile(FontPath);
        return fonts;
    });

    /// <param name="size">Размер, как в теме экрана: там это пиксели (проверено по фото).</param>
    public static Font LiveFont(float size) =>
        LiveFonts.Value.Families.Length > 0
            ? new Font(LiveFonts.Value.Families[0], size, GraphicsUnit.Pixel)
            : new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);

    public static void Card(Graphics g, Rectangle r, Color color)
    {
        using var path = new GraphicsPath();
        var d = Math.Max(1, Math.Min(32, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        using var fill = new SolidBrush(color);
        g.FillPath(fill, path);
    }
}
