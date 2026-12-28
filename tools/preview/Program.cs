using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MiniScreen.Core;
using MiniScreen.Live;

// Запускать из корня репозитория:
//   dotnet run --project tools/preview -- theme <id> <секунда> <файл.png> [нагрев 0..1]
//   dotnet run --project tools/preview -- scene <id> <секунда> <файл.png> [надпись]
if (args.Length < 4 || args[0] is not ("theme" or "scene"))
{
    Console.Error.WriteLine("theme <id> <секунда> <файл.png> [нагрев 0..1]  |  scene <id> <секунда> <файл.png> [надпись]");
    return 1;
}
var root = Directory.GetCurrentDirectory();
var time = double.Parse(args[2], CultureInfo.InvariantCulture);
using var engine = new Engine(root, poll: false);

if (args[0] == "theme")
{
    var heat = args.Length > 4 ? float.Parse(args[4], CultureInfo.InvariantCulture) : 0.6f;
    var layout = engine.Layouts.Get(args[1]);
    // Анимации копят ход от кадра к кадру, поэтому доходим до нужной секунды обычными шагами.
    for (var t = Math.Max(0, time - 2); time > 0 && t < time; t += 1 / 30.0) engine.Render(layout, data: Demo(heat), time: t + 0.001).Dispose();
    using var picture = engine.Render(layout, data: Demo(heat), time: time);
    picture.Save(args[3], ImageFormat.Png);
    return 0;
}

var scenes = Modules.Load<IScene>();
var scene = scenes.FirstOrDefault(s => s.Id == args[1]);
if (scene is null) { Console.Error.WriteLine("Есть сценки: " + string.Join(", ", scenes.Select(s => s.Id))); return 1; }
using (var theme = engine.Render(engine.Layouts.Get(LayoutStore.Main), data: Demo(0.5f)))
{
    var area = new Rectangle(0, 0, FrameCodec.Width, FrameCodec.Height);
    var under = new byte[area.Width * area.Height * 4];
    var output = new byte[under.Length];
    var bits = theme.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    Marshal.Copy(bits.Scan0, under, 0, under.Length);
    theme.UnlockBits(bits);
    // libgdiplus падает на шрифтах из файла: вне Windows берём установленные в систему.
    var fonts = OperatingSystem.IsWindows() ? Path.Combine(root, "web", "fonts") : "";
    var effect = scene.Make(args.Length > 4 ? args[4] : "Надпись", new SceneFonts(fonts), hold: false);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    effect.Draw(under, output, Math.Min(time, effect.Seconds));
    Console.WriteLine($"Длится {effect.Seconds} с, первый кадр нарисован за {clock.ElapsedMilliseconds} мс");
    bits = theme.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    Marshal.Copy(output, 0, bits.Scan0, output.Length);
    theme.UnlockBits(bits);
    theme.Save(args[3], ImageFormat.Png);
}
return 0;

// Показания для примера; heat 0 — холодно и тихо, 1 — полная нагрузка.
static Dictionary<string, object> Demo(float heat)
{
    var data = new Dictionary<string, object>
    {
        ["cpu.name"] = "Core i5", ["gpu.name"] = "RTX", ["cpu.temp"] = 35 + 55 * heat, ["gpu.temp"] = 33 + 55 * heat,
        ["cpu.load"] = 4 + 94 * heat, ["gpu.load"] = 3 + 96 * heat, ["cpu.fan"] = 600 + 1300 * heat, ["gpu.fan"] = 20 + 75 * heat,
        ["cpu.clock"] = 800 + 4500 * heat, ["cpu.power"] = 20 + 150 * heat, ["core.busy"] = MathF.Round(14 * heat), ["core.count"] = 14f, ["uptime"] = 12300f,
        ["gpu.clock"] = 210 + 2400 * heat, ["gpu.power"] = 18 + 290 * heat, ["gpu.vram.used"] = 1 + 12 * heat, ["gpu.vram.total"] = 16f,
        ["gpu.memclock"] = 405 + 11000 * heat, ["gpu.memtemp"] = 34 + 50 * heat, ["gpu.hotspot"] = 40 + 55 * heat,
        ["ram.temp"] = 40f, ["ram.clock"] = 4800f, ["ram.used"] = 8 + 12 * heat, ["ram.total"] = 32f, ["ram.load"] = (8 + 12 * heat) / 0.32f,
        ["disk.load"] = 62f, ["disk.free"] = 412f, ["net.down"] = 0.1f + 18 * heat, ["net.up"] = 0.05f + 2 * heat,
        ["game.fps"] = 144 - 60 * heat, ["game.frametime"] = 1000 / (144 - 60 * heat),
        ["weather.temp"] = 17f, ["weather.feels"] = 16f, ["weather.max"] = 21f, ["weather.min"] = 10f, ["weather.humidity"] = 64f, ["weather.wind"] = 2.4f,
        ["game.title"] = "Название игры", ["game.avg"] = 118f, ["game.low"] = 82f, ["game.peak.gpu"] = 36 + 55 * heat, ["game.peak.cpu"] = 38 + 55 * heat,
        ["claude.state"] = "working", ["claude.task"] = "Делаю заставку под игру", ["claude.step"] = 3f, ["claude.total"] = 5f,
        ["weather.text"] = "В основном ясно", ["weather.city"] = "Город", ["message"] = " ", ["claude"] = " ",
    };
    foreach (var letter in "CD") data[$"disk.{letter}.free"] = 412f;
    for (var i = 0; i < 64; i++) data[$"core.{i}"] = Math.Clamp(100 * heat * (0.6f + 0.6f * MathF.Sin(i * 2.1f)), 1, 100);
    for (var i = 1; i <= 8; i++) data[$"fan.{i}"] = 700 + 500 * heat;
    return data;
}
