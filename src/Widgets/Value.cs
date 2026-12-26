using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Живое значение: время, загрузка, температура, сообщение.</summary>
public sealed class Value : ILiveWidget
{
    public string Type => "value";
    public string Title => "Значение";
    public (int W, int H) DefaultSize => (220, 90);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("data", "Что показывать", "select", "time",
            DataCatalog.Items.Where(i => i.Available).Select(i => new Choice(i.Key, i.Title)).ToList()),
        new("size", "Размер", "number", 56),
        new("color", "Цвет", "color", "#ffffff"),
    };

    private static DataCatalog.Item Item(WidgetConfig c) =>
        DataCatalog.Items.FirstOrDefault(i => i.Key == c.Str("data", "time"))
        ?? throw new ArgumentException($"нет значения «{c.Str("data", "")}»");

    private static float Size(WidgetConfig c) => Math.Clamp(c.Num("size", 56), 8, 300);

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        using var font = Paint.LiveFont(Size(c));
        using var brush = new SolidBrush(Paint.Parse(c.Str("color", "#ffffff")));
        // Экран ставит текст ниже и правее, чем GDI+; поправка подобрана по фото экрана.
        var size = Size(c);
        g.DrawString(Item(c).Text(frame.Data), font, brush, c.X + 0.05f * size, c.Y + 0.285f * size,
            StringFormat.GenericTypographic);
    }

    public IEnumerable<ThemeElement> ToScreen(WidgetConfig c) => new ThemeElement[] { new(new[]
    {
        ("z", "2"), ("y", $"{c.Y}"), ("x", $"{c.X}"), ("type", "8"), ("text_str", Item(c).Sample),
        ("text_size", ((int)Size(c)).ToString(CultureInfo.InvariantCulture)), ("text_family", "Microsoft YaHei"),
        ("text_customFont_path", "/fonts/Oswald-DemiBold.ttf"), ("text_customFont_flag", "1"),
        ("text_IsBold", "0"), ("system_data_name", Item(c).Key), ("system_data_flag", "1"),
        ("scale", "1"), ("rotate", "0"), ("lock", "1"), ("itemName", "Text1"),
        ("front_color", Paint.ThemeColor(c.Str("color", "#ffffff"))),
    }, NeedsFont: true) };
}
