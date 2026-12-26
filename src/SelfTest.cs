using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MiniScreen.Core;
using MiniScreen.Device;

namespace MiniScreen;

/// <summary>Проверки без внешних пакетов: dotnet run -- --selftest. Экран не трогают.</summary>
public static class SelfTest
{
    public static int Run(string root)
    {
        var failed = 0;
        void Check(string name, Func<bool> test)
        {
            bool ok;
            try { ok = test(); }
            catch (Exception e) { ok = false; Console.WriteLine($"     {e.Message}"); }
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}");
            if (!ok) failed++;
        }

        using var engine = new Engine(root, poll: false);

        Check("CRC32 совпадает с тем, что шлёт PC Monitor", () => Protocol.Crc32("28"u8) == 0x84ABFE10);
        Check("сообщение собирается и разбирается", () =>
        {
            var bytes = Protocol.Build(Command.Brightness, "28"u8.ToArray()).ToList();
            var message = Protocol.TryParse(bytes);
            return message is { Command: Command.Brightness } && message.Payload.Length == 2 && bytes.Count == 0;
        });
        Check("половина сообщения не разбирается", () =>
            Protocol.TryParse(Protocol.Build(Command.Data, new byte[50]).Take(60).ToList()) is null);
        Check("повреждённое сообщение отбрасывается", () =>
        {
            var bytes = Protocol.Build(Command.Data, new byte[] { 1, 2, 3 });
            bytes[^1] ^= 1;
            return Protocol.TryParse(bytes.ToList()) is null;
        });
        Check("словарь строк туда и обратно", () =>
            Protocol.DecodeMap(Protocol.EncodeMap(new[] { ("ключ", "48℃") }))["ключ"] == "48℃");

        var layout = engine.Layout;
        Check("макет из themes/layout.json не пустой", () => layout.Widgets.Count > 0);
        Check("все элементы макета известны", () => layout.Widgets.All(w => engine.Widgets.ContainsKey(w.Type)));
        Check("каждый элемент рисуется с настройками по умолчанию", () => engine.Widgets.Values.All(w =>
        {
            var config = new WidgetConfig { Type = w.Type, W = w.DefaultSize.W, H = w.DefaultSize.H };
            using var bitmap = new System.Drawing.Bitmap(1024, 600);
            using var g = System.Drawing.Graphics.FromImage(bitmap);
            w.Draw(g, config, new Frame(new Dictionary<string, object>(), root));
            return true;
        }));
        Check("неподходящий макет отклоняется", () =>
        {
            try { Engine.Validate(new Layout { Widgets = { new WidgetConfig { W = 0 } } }); return false; }
            catch (ArgumentException) { return true; }
        });
        Check("файл темы собирается", () =>
        {
            var file = ScreenTheme.Build(engine, layout, new byte[] { 1, 2, 3 });
            return Encoding.ASCII.GetString(file, 0, 10) == "Author:SYK" && file.Length > 1000;
        });
        Check("после полосок и колец нет поля вложения", () =>
            engine.Widgets.Values.OfType<ILiveWidget>().All(w =>
                w.ToScreen(new WidgetConfig { Type = w.Type }).HasResourceSlot == (w.Type == "value")));
        Check("макет переживает сохранение в JSON", () =>
            JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(layout, Engine.Json), Engine.Json)!
                .Widgets.Count == layout.Widgets.Count);

        Console.WriteLine(failed == 0 ? "Все проверки прошли" : $"Не прошло: {failed}");
        return failed == 0 ? 0 : 1;
    }
}
