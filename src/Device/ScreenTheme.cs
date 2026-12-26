using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using MiniScreen.Core;

namespace MiniScreen.Device;

/// <summary>Собирает из макета файл .Theme (формат описан в docs/PROTOCOL.md).</summary>
public static class ScreenTheme
{
    public const string Name = "MiniPC";

    public static byte[] Build(Engine engine, Layout layout, byte[] fontFile)
    {
        var size = $"{layout.Width}x{layout.Height}";
        var live = layout.Widgets
            .Where(c => engine.Widgets.GetValueOrDefault(c.Type) is ILiveWidget)
            .Select(c => ((ILiveWidget)engine.Widgets[c.Type]).ToScreen(c))
            .ToList();

        using var png = new MemoryStream();
        using (var bitmap = engine.Render(layout, live: false)) bitmap.Save(png, ImageFormat.Png);

        var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes("Author:SYKVersion: V1.0.0Description: NULL"));
        file.Write(Protocol.EncodeMap(new[]
        {
            ("canvas_w", $"{layout.Width}"), ("canvas_rotate", "0"),
            ("canvas_h", $"{layout.Height}"), ("canvas_flip", "0"),
        }));
        Number(file, (uint)live.Count + 1);

        Element(file, png.ToArray(), new[]
        {
            ("z", "1"), ("y", "0"), ("x", "0"), ("type", "7"), ("scale", "1"), ("rotate", "0"),
            ("path", $"/image/{size}/{Name}.png"), ("maxWidth", $"{layout.Width}"),
            ("maxHeight", $"{layout.Height}"), ("lock", "1"), ("id", "1"),
        });

        var fontSent = false;
        var ids = new Dictionary<string, int> { ["7"] = 1 }; // номера у экрана свои для каждого типа
        for (var i = 0; i < live.Count; i++)
        {
            var element = live[i];
            var needsFont = element.NeedsFont && !fontSent;
            fontSent |= needsFont;
            var type = element.Properties.First(p => p.Key == "type").Value;
            ids[type] = ids.GetValueOrDefault(type) + 1;
            var properties = element.Properties.Append(("id", $"{ids[type]}")).ToArray();
            if (element.HasResourceSlot) Element(file, needsFont ? fontFile : null, properties);
            else file.Write(Protocol.EncodeMap(properties));
        }
        return file.ToArray();
    }

    private static void Number(Stream stream, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        stream.Write(b);
    }

    private static void Element(Stream stream, byte[]? resource, IReadOnlyList<(string, string)> properties)
    {
        stream.Write(Protocol.EncodeMap(properties));
        Number(stream, resource is null ? 0u : 1u);
        if (resource is null) return;
        Number(stream, (uint)resource.Length);
        Number(stream, (uint)resource.Length);
        stream.Write(resource);
    }
}
