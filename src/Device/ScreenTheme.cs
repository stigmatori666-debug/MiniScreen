using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using MiniScreen.Core;

namespace MiniScreen.Device;

/// <summary>Живое значение, которое рисует сам экран: текст или полоска.</summary>
public sealed class LiveItem
{
    public bool Bar { get; set; }
    public string Data { get; set; } = "";
    public string Sample { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    public int Size { get; set; } = 32;
    public string Color { get; set; } = "#ffffff";
}

/// <summary>Своя тема для экрана: неподвижный фон рисуем мы, значения обновляет экран.</summary>
public sealed class ScreenTheme
{
    public string Name { get; set; } = "MiniPC";
    public Theme Background { get; set; } = new();
    public List<LiveItem> Live { get; set; } = new();

    public static ScreenTheme Load(string root)
    {
        var theme = JsonSerializer.Deserialize<ScreenTheme>(
            File.ReadAllText(Path.Combine(root, "themes", "screen.json")), Engine.Json)!;
        foreach (var c in theme.Name)
            if (!char.IsAsciiLetterOrDigit(c)) throw new ArgumentException("Имя темы: только латиница и цифры");
        return theme;
    }

    /// <summary>Примерный вид на экране (для предпросмотра).</summary>
    public Bitmap Preview(Engine engine, byte[] fontFile)
    {
        var bitmap = engine.Render(Background);
        using var g = Graphics.FromImage(bitmap);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path, fontFile);
        using var fonts = new PrivateFontCollection();
        fonts.AddFontFile(path);
        foreach (var item in Live)
        {
            using var brush = new SolidBrush(Paint.Parse(item.Color));
            if (item.Bar)
            {
                using var back = new SolidBrush(System.Drawing.Color.FromArgb(85, 85, 85));
                g.FillRectangle(back, item.X, item.Y, item.W, item.H);
                g.FillRectangle(brush, item.X, item.Y, item.W * 0.4f, item.H);
                continue;
            }
            using var font = new Font(fonts.Families[0], item.Size * 4 / 3f, FontStyle.Regular, GraphicsUnit.Pixel);
            g.DrawString(item.Sample, font, brush, item.X, item.Y);
        }
        return bitmap;
    }

    /// <summary>Собирает файл .Theme (формат описан в docs/PROTOCOL.md).</summary>
    public byte[] Build(Engine engine, byte[] fontFile)
    {
        var size = $"{Background.Width}x{Background.Height}";
        using var png = new MemoryStream();
        using (var bitmap = engine.Render(Background)) bitmap.Save(png, ImageFormat.Png);

        var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes("Author:SYKVersion: V1.0.0Description: NULL"));
        file.Write(Protocol.EncodeMap(new[]
        {
            ("canvas_w", Background.Width.ToString()), ("canvas_rotate", "0"),
            ("canvas_h", Background.Height.ToString()), ("canvas_flip", "0"),
        }));
        Number(file, (uint)Live.Count + 1);

        Element(file, png.ToArray(),
            ("z", "1"), ("y", "0"), ("x", "0"), ("type", "7"), ("scale", "1"), ("rotate", "0"),
            ("path", $"/image/{size}/{Name}.png"), ("maxWidth", $"{Background.Width}"),
            ("maxHeight", $"{Background.Height}"), ("lock", "1"), ("id", "1"));

        var fontSent = false;
        var id = 1;
        foreach (var item in Live)
        {
            id++;
            var c = Paint.Parse(item.Color);
            var color = $"r={c.R},g={c.G},b={c.B},a=255";
            if (item.Bar)
            {
                Element(file, null,
                    ("z", "2"), ("y", $"{item.Y}"), ("x", $"{item.X}"), ("w", $"{item.W}"), ("type", "102"),
                    ("system_data_name", item.Data), ("system_data_flag", "1"), ("scale", "1"), ("rotate", "0"),
                    ("lock", "1"), ("lineargradient_flag", "0"), ("lineargradient_color", color),
                    ("itemName", "bar"), ("id", $"{id}"), ("h", $"{item.H}"), ("front_color", color),
                    ("corner_radius", "6"), ("border_width", "0"), ("border_color", "r=0,g=0,b=0,a=0"),
                    ("back_color", "r=60,g=70,b=80,a=255"));
                continue;
            }
            Element(file, fontSent ? null : fontFile,
                ("z", "2"), ("y", $"{item.Y}"), ("x", $"{item.X}"), ("type", "8"), ("text_str", item.Sample),
                ("text_size", item.Size.ToString(CultureInfo.InvariantCulture)), ("text_family", "Microsoft YaHei"),
                ("text_customFont_path", "/fonts/Oswald-DemiBold.ttf"), ("text_customFont_flag", "1"),
                ("text_IsBold", "0"), ("system_data_name", item.Data), ("system_data_flag", "1"),
                ("scale", "1"), ("rotate", "0"), ("lock", "1"), ("itemName", "Text1"), ("id", $"{id}"),
                ("front_color", color));
            fontSent = true;
        }
        return file.ToArray();
    }

    private static void Number(Stream stream, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        stream.Write(b);
    }

    private static void Element(Stream stream, byte[]? resource, params (string, string)[] properties)
    {
        stream.Write(Protocol.EncodeMap(properties));
        Number(stream, resource is null ? 0u : 1u);
        if (resource is null) return;
        Number(stream, (uint)resource.Length);
        Number(stream, (uint)resource.Length);
        stream.Write(resource);
    }
}
