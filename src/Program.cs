using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MiniScreen;
using MiniScreen.App;
using MiniScreen.Core;
using MiniScreen.Device;
using MiniScreen.Live;

const string Url = "http://127.0.0.1:5599";
// Из автозапуска текущая папка чужая, поэтому папку программы ищем от самого exe.
// root — сама программа (web, device), home — темы, картинки и настройки пользователя.
var folders = Folders.Find();
var (root, home) = (folders.Code, folders.Data);
Directory.SetCurrentDirectory(home);
if (args.Contains("--selftest")) return SelfTest.Run(home);
// Сколько миллисекунд уходит на один кадр темы у компьютера (без экрана и окон): --bench heat,claude
if (Array.IndexOf(args, "--bench") is var bench and >= 0 && bench + 1 < args.Length)
{
    using var measured = new Engine(root, poll: false);
    foreach (var id in args[bench + 1].Split(','))
    {
        var layout = measured.Layouts.Get(id);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        for (var i = 0; i < 60; i++) measured.Render(layout, true, null, 1 + i / 21.0).Dispose();
        var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu;
        Console.WriteLine($"{id}: {clock.Elapsed.TotalMilliseconds / 60:0.0} мс, ядер {used.TotalMilliseconds / 60:0.0} мс, {layout.Width}x{layout.Height}");
        foreach (var widget in layout.Widgets)
        {
            var alone = new Layout { Width = layout.Width, Height = layout.Height, Widgets = new() { widget } };
            clock.Restart();
            for (var i = 0; i < 30; i++) measured.Render(alone, true, null, 1 + i / 21.0, overlay: true).Dispose();
            Console.WriteLine($"   {widget.Type}: {clock.Elapsed.TotalMilliseconds / 30:0.0} мс");
        }
    }
    return 0;
}
// Что видит Windows и получится ли переключить на телевизор и обратно; ничего не меняет.
if (args.Contains("--displays"))
{
    Console.WriteLine(Displays.Report(Settings.Load(home)));
    return 0;
}
// При удалении программы: убрать из настроек Claude Code то, что дописали сами.
if (args.Contains("--claude-disconnect"))
{
    try { ClaudeLink.Disconnect(ClaudeLink.File); return 0; }
    catch (Exception e) { Console.Error.WriteLine($"Claude: {e.Message}"); return 1; }
}

// Второй запуск только открывает окно: экран и порт 5599 одни.
using var instance = new Mutex(false, "MiniScreen-5599");
using var openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "MiniScreen-5599-open");
try
{
    if (!instance.WaitOne(args.Contains("--restarted") ? 20000 : 0))
    {
        if (!args.Contains("--tray"))
        {
            Tray.AllowForeground(); // этот запуск сделал человек: передаём его право вывести окно вперёд
            openSignal.Set(); // окно откроет уже запущенная программа
        }
        return 0;
    }
}
catch (AbandonedMutexException) { /* прошлый экземпляр упал, место свободно */ }

Console.SetError(new Log(home, Console.Error));
var settings = Settings.Load(home);
var updater = new Updater(folders);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseSetting("urls", Url);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
using var engine = new Engine(home);
var screen = engine.Output<ScreenLink>();
using var player = new Player();

// Только этот компьютер: чужие сайты в браузере не должны достучаться до программы.
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    var origin = context.Request.Headers.Origin.ToString();
    if (host is not ("127.0.0.1" or "localhost") ||
        (origin.Length > 0 && origin != $"http://{context.Request.Host}"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    try { await next(); }
    catch (Exception e) when (e is JsonException or ArgumentException or FormatException or IOException)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(e.Message);
    }
});

var web = new PhysicalFileProvider(Path.Combine(root, "web"));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = web });
app.UseStaticFiles(new StaticFileOptions { FileProvider = web });

async System.Threading.Tasks.Task<T> Body<T>(HttpRequest request)
{
    if (!request.HasJsonContentType()) throw new ArgumentException("Нужен JSON");
    return await JsonSerializer.DeserializeAsync<T>(request.Body, Engine.Json)
           ?? throw new ArgumentException("Пустой запрос");
}

Layout Get(string? id) => engine.Layouts.Get(id ?? LayoutStore.Main);

// Фоновая работа: сам подключает экран и переподключает после обрыва.
var connecting = 0;
using var keeper = new System.Threading.Timer(_ =>
{
    if (!settings.AutoConnect || screen.Connected || Interlocked.Exchange(ref connecting, 1) == 1) return;
    try { screen.Connect(); }
    catch (Exception e) { Console.Error.WriteLine($"Подключение: {e.Message}"); }
    finally { connecting = 0; }
}, null, 1000, 5000);

using var watchdog = new Watchdog(() => engine.Beat, reason =>
{
    Console.Error.WriteLine($"Сторож: {reason}");
    // Не чаще раза в десять минут, чтобы не крутиться по кругу.
    if (DateTime.UtcNow - settings.LastRestart < TimeSpan.FromMinutes(10)) return;
    settings.LastRestart = DateTime.UtcNow;
    settings.Save();
    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--tray --restarted") { UseShellExecute = false });
    Environment.Exit(1); // зависший поток обычным выходом не остановить
});

(engine.CpuAlert, engine.GpuAlert) = (settings.CpuAlert, settings.GpuAlert);
MiniScreen.Sensors.WeatherSensor.City = settings.City;
using var switcher = new ThemeSwitcher(engine.Layouts, screen, settings);
var watch = new GameWatch { GpuLoad = () => engine.Data.TryGetValue("gpu.load", out var busy) && busy is float load ? load : 0 };
var game = new GameMode(home, watch.Front, GameWatch.Alive) { Enabled = settings.GameMode };

void Connect(bool on)
{
    if (!on) switcher.Restore();
    settings.AutoConnect = on; // отключил сам пользователь: не подключать обратно
    settings.Save();
    if (on) screen.Connect(); else screen.Disconnect();
}

// Пульт с телефона; сам сервер включается ниже, когда готово всё, чем он управляет.
var pairing = new Pairing(settings, settings.Save);
Remote? remote = null;
void ApplyRemote()
{
    if (remote is null) return;
    try { if (settings.Remote) remote.Start(); else remote.Stop(); }
    catch (Exception e) { Console.Error.WriteLine($"Пульт: {e.Message}"); }
}


// Что рисовать сейчас: пока Claude занят, его экран; в игре не перебиваем (там своя картинка).
(string Id, DateTime Until) asked = ("", default);
string OnScreen()
{
    var now = engine.Data;
    bool Has(string id) => engine.Layouts.All.Any(l => l.Id == id);
    // Только что попросили голосом: пока не прошло время, это важнее самопоказа Claude, Steam и игры.
    if (DateTime.UtcNow < asked.Until && settings.Rotation is not (90 or 270) && Has(asked.Id)) return asked.Id;
    // Экран стоит боком: годятся только макеты «стоя».
    if (settings.Rotation is 90 or 270 && Has("vertical"))
    {
        var chosen = engine.Layouts.Get(switcher.Shown);
        return chosen.Height > chosen.Width ? switcher.Shown : "vertical";
    }
    if (now.ContainsKey("game.fps") || now.ContainsKey("game.title")) return switcher.Shown;
    // Сам экран Claude всплывает, только когда нужен пользователь: ждут «Да» или всё готово. Пока идёт работа, хватает значка в углу.
    if (settings.ClaudeAuto && now.GetValueOrDefault("claude.state") is "waiting" or "done" && Has("claude")) return "claude";
    if (settings.SteamAuto && now.ContainsKey("steam.state") && Has("steam")) return "steam";
    return switcher.Shown;
}
screen.Pictures = source => source == ThemePicture.Source
    ? new ThemePicture(engine, OnScreen, () => settings.Slide, () => settings.Animate, () => settings.GameFrames, () => settings.Rotation, () => settings.ScreenEffects)
    : new DesktopCapture(source);

// Когда на экране не ролик и не монитор, рисуем туда тему. После неудачи ждём, чтобы не долбить экран.
var themesLock = new object();
var themesRetry = DateTime.MinValue;
void Themes()
{
    lock (themesLock)
    {
        // Без связи с экраном второй монитор не виден: убираем его, чтобы окна не терялись.
        if (settings.SecondScreen && !screen.Connected) VirtualMonitor.Detach();
        if (!screen.Connected || screen.Live is not null || DateTime.UtcNow < themesRetry) return;
        if (!settings.PcThemes && !settings.SecondScreen) return;
        themesRetry = DateTime.UtcNow.AddSeconds(30);
        try
        {
            var second = settings.SecondScreen && VirtualMonitor.Attach();
            if (!second && !settings.PcThemes) return;
            screen.StartLive(second ? "screen2" : ThemePicture.Source, File.ReadAllBytes(Path.Combine(root, "device", "cast")));
        }
        catch (Exception e) { Console.Error.WriteLine($"Темы с компьютера: {e.Message}"); }
    }
}
using var painter = new System.Threading.Timer(_ => Themes(), null, 2000, 2000);

// Предел кадров спрашивают перед каждым кадром, а загрузку процессора берём раз в секунду.
var rate = new FrameRate();
var rateClock = Stopwatch.StartNew();
var (rateAt, rateNow) = (-1.0, 0);
screen.FrameLimit = () =>
{
    var seconds = rateClock.Elapsed.TotalSeconds;
    if (seconds - rateAt < 1 && settings.LiveFps == FrameRate.Auto) return rateNow;
    rateAt = seconds;
    var cpu = settings.LiveFps == FrameRate.Auto && engine.Data.TryGetValue("cpu.load", out var load) ? (float)load : 0;
    return rateNow = rate.Limit(settings.LiveFps, cpu, seconds);
};

var images = Path.Combine(home, "assets", "images");

// skip — без этих элементов, only — только они на прозрачном фоне: окно двигает их отдельно от остального.
app.MapGet("/preview.png", (HttpContext context, string? id, string? skip, string? only) =>
{
    var layout = Get(id);
    var list = only ?? skip;
    if (list is not null)
    {
        var chosen = list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => int.TryParse(t, out var n) ? n : -1).ToHashSet();
        layout = new Layout
        {
            Width = layout.Width, Height = layout.Height, BackgroundTop = layout.BackgroundTop, BackgroundBottom = layout.BackgroundBottom,
            Widgets = layout.Widgets.Where((_, n) => chosen.Contains(n) == (only is not null)).ToList(),
        };
    }
    using var bitmap = engine.Render(layout, overlay: only is not null);
    var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Bytes(stream.ToArray(), "image/png");
});
app.MapGet("/api/layout", (string? id) => Results.Json(Get(id), Engine.Json));
app.MapPost("/api/layout", async (HttpRequest request, string? id) =>
{
    Get(id); // новые темы создаются только копированием
    engine.Layouts.Save(id ?? LayoutStore.Main, await Body<Layout>(request));
    return Results.Ok();
});
app.MapGet("/api/layouts", () => Results.Json(
    engine.Layouts.All.Select(l => new { l.Id, l.Layout.Title }), Engine.Json));
app.MapPost("/api/layouts", (string from) => Results.Json(engine.Layouts.Copy(from)));
app.MapDelete("/api/layouts", (string id) =>
{
    engine.Layouts.Delete(id);
    if (switcher.Shown == id) switcher.Show(LayoutStore.Main); // удалённую тему показывать нечем
    return Results.Ok();
});
app.MapGet("/api/widgets", () => Results.Json(engine.Widgets.Values.Select(w => new
{
    w.Type, w.Title, Live = w is ILiveWidget, w.DefaultSize.W, w.DefaultSize.H, w.Fields,
}), Engine.Json));
app.MapGet("/api/data", () => Results.Json(engine.Data));

app.MapGet("/api/bounds", (string? id) => Results.Json(engine.Ink(Get(id))
    .Select(r => r is { } a ? new { a.X, a.Y, W = a.Width, H = a.Height } : null), Engine.Json));

app.MapGet("/api/images", () => Results.Json(Directory.Exists(images)
    ? Directory.GetFiles(images).Select(Path.GetFileName).ToArray()
    : Array.Empty<string?>()));
app.MapPost("/api/images", async (HttpRequest request, string name) =>
{
    if (request.ContentType is not ("image/png" or "image/jpeg")) throw new ArgumentException("Нужна картинка PNG или JPG");
    if (request.ContentLength is not (> 0 and <= 15_000_000)) throw new ArgumentException("Файл больше 15 МБ");
    var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    buffer.Position = 0;
    using var image = Image.FromStream(buffer); // не картинка → ошибка
    var safe = new string(Path.GetFileNameWithoutExtension(name).Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(60).ToArray());
    var file = (safe.Length == 0 ? "picture" : safe) + ".png";
    Directory.CreateDirectory(images);
    image.Save(Path.Combine(images, file), ImageFormat.Png);
    return Results.Json(file);
});

// Сообщение на экран: им может пользоваться любой скрипт на этом компьютере (см. say.ps1).
app.MapPost("/api/message", async (HttpRequest request) =>
{
    var message = await Body<MessageBody>(request);
    var claude = message.From == "claude";
    engine.SetMessage(message.Text ?? "", claude);
    var key = claude ? "Claude" : "Message";
    var shown = engine.Layouts.All.Any(l => l.Layout.Widgets.Any(w => w.Type == "value" && w.Str("data", "") == key));
    return Results.Json(new { shown }, Engine.Json);
});

object ScreenState() => new { screen.Connected, screen.Status, screen.Themes, settings.PcThemes };
// Чем занят Claude: сеансы сообщают сами (ClaudeState.cs).
app.MapPost("/api/claude", async (HttpRequest request) =>
{
    ClaudeState.Accept(await Body<ClaudeState.Report>(request), DateTime.UtcNow);
    return Results.Ok();
});
// Сигналы самого Claude Code. Ответ пустой: в разговор с Claude ничего не добавляется.
app.MapPost("/api/claude/hook", async (HttpRequest request) =>
{
    if (ClaudeHooks.Translate(await Body<JsonElement>(request)) is { } report) ClaudeState.Accept(report, DateTime.UtcNow);
    return Results.Ok();
});
app.MapPost("/api/claude/status", async (HttpRequest request) =>
{
    var (report, line) = ClaudeHooks.Limits(await Body<JsonElement>(request));
    if (report is not null) ClaudeState.Accept(report, DateTime.UtcNow);
    return Results.Text(line, "text/plain; charset=utf-8");
});
object ClaudeLinked(bool limits = true) => new { Connected = ClaudeLink.Connected(ClaudeLink.File), File = ClaudeLink.File, Limits = limits };
app.MapGet("/api/claude/link", () => Results.Json(ClaudeLinked(), Engine.Json));
app.MapPost("/api/claude/link", async (HttpRequest request) =>
{
    var body = await Body<ScreenAction>(request);
    var limits = true;
    try
    {
        if (body.Action == "connect") limits = ClaudeLink.Connect(ClaudeLink.File);
        else if (body.Action == "disconnect") ClaudeLink.Disconnect(ClaudeLink.File);
        else throw new ArgumentException("Неизвестное действие");
    }
    catch (JsonException) { throw new ArgumentException("Файл настроек Claude не читается, ничего не менял"); }
    catch (UnauthorizedAccessException) { throw new ArgumentException("Нет доступа к настройкам Claude"); }
    return Results.Json(ClaudeLinked(limits), Engine.Json);
});
app.MapGet("/api/screen", () => Results.Json(ScreenState(), Engine.Json));
void ScreenDo(ScreenAction body)
{
    switch (body.Action)
    {
        case "connect": Connect(true); break;
        case "disconnect": Connect(false); break;
        case "theme":
            // Своя тема экрана: компьютер перестаёт рисовать.
            if (settings.PcThemes) { settings.PcThemes = false; settings.Save(); screen.StopLive(); }
            screen.SelectTheme(body.Value ?? ""); switcher.Chosen(body.Value ?? ""); break;
        case "next": switcher.Skip(); break;
        case "brightness":
            var light = Math.Clamp(int.Parse(body.Value ?? ""), 5, 100);
            screen.SetBrightness(light);
            settings.Brightness = light; settings.Save();
            break;
        case "upload":
            var id = body.Value ?? LayoutStore.Main;
            if (settings.PcThemes)
            {
                engine.Layouts.Get(id); // неизвестная тема даст ошибку
                switcher.Show(id);
                if (screen.Live is { Source: not ThemePicture.Source }) { screen.StopLive(); player.Close(); themesRetry = DateTime.MinValue; }
                Themes();
                break;
            }
            var layout = engine.Layouts.Get(id);
            var name = LayoutStore.ScreenName(id);
            var font = File.ReadAllBytes(Paint.FontPath);
            screen.Upload(name, layout.Width, layout.Height, file => ScreenTheme.Build(engine, layout, file, font));
            break;
        default: throw new ArgumentException("Неизвестное действие");
    }
}
app.MapPost("/api/screen", async (HttpRequest request) =>
{
    ScreenDo(await Body<ScreenAction>(request));
    return Results.Json(ScreenState(), Engine.Json);
});

void Start(string source) => screen.StartLive(source, File.ReadAllBytes(Path.Combine(root, "device", "cast")));
object LiveState() => new
{
    On = screen.Live is not null, screen.Live?.Source, screen.Live?.Video, screen.Live?.Fps, screen.Live?.CaptureMs, screen.Live?.WorstGapMs, Device = screen.Live?.Screen, screen.Status, screen.Color.Gamma,
};
app.MapGet("/api/live", () => Results.Json(LiveState(), Engine.Json));
app.MapGet("/api/live/windows", () => Results.Json(DesktopCapture.Windows()
    .Select(w => new { Id = "hwnd:" + w.Window, w.Title }), Engine.Json));
app.MapGet("/api/live.png", (HttpContext context) =>
{
    if (screen.Live is not { } live) return Results.NotFound();
    using var bitmap = new Bitmap(FrameCodec.Width, FrameCodec.Height, PixelFormat.Format32bppRgb);
    var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
    System.Runtime.InteropServices.Marshal.Copy(live.Shown(), 0, data.Scan0, FrameCodec.Width * FrameCodec.Height * 4);
    bitmap.UnlockBits(data);
    var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Bytes(stream.ToArray(), "image/png");
});
app.MapPost("/api/live", async (HttpRequest request) =>
{
    var body = await Body<ScreenAction>(request);
    // Любой другой источник или «Стоп» выключает второй монитор.
    var second = body.Action == "start" && body.Value == "screen2";
    if (second && !VirtualMonitor.Installed) throw new ArgumentException("Драйвер второго монитора не установлен (display/install.ps1)");
    if (body.Action is "start" or "stop" or "youtube")
    {
        if (settings.SecondScreen && !second) VirtualMonitor.Detach();
        settings.SecondScreen = second; settings.Save();
        if (second && !VirtualMonitor.Attach()) throw new ArgumentException("Не получилось включить второй монитор");
    }
    switch (body.Action)
    {
        case "start": Start(body.Value ?? "monitor"); break;
        case "youtube":
            Player.VideoId(body.Value ?? ""); // ошибка в ссылке не должна прерывать то, что уже идёт
            if (!screen.Connected) throw new ArgumentException("Сначала подключите экран");
            themesRetry = DateTime.UtcNow.AddSeconds(30); // пока открывается плеер, тему не рисуем
            screen.StopLive();
            Start($"hwnd:{player.Open(body.Value!, body.Sound)}");
            break;
        case "stop": screen.StopLive(); player.Close(); themesRetry = DateTime.MinValue; Themes(); break;
        case "gamma": screen.Color.Set(double.Parse(body.Value ?? "", System.Globalization.CultureInfo.InvariantCulture)); break;
        // Номер столбца, где серый квадрат слился с полосками.
        case "calibrated":
            var column = int.Parse(body.Value ?? "");
            if (column < 1 || column > CalibrationPicture.Grays.Length) throw new ArgumentException("Нет такого столбца");
            screen.Color.Set(CalibrationPicture.GammaOf(column));
            break;
        default: throw new ArgumentException("Неизвестное действие");
    }
    return Results.Json(LiveState(), Engine.Json);
});

object SettingsState() => new
{
    Autostart = Autostart.Enabled, settings.StartInTray, settings.AutoConnect, settings.CarouselSeconds, settings.CarouselSkip, settings.HiddenThemes, settings.LiveFps,
    settings.PcThemes, settings.Slide, settings.CpuAlert, settings.GpuAlert, settings.Scenes, settings.Brightness, settings.Remote, settings.City, settings.Animate, settings.ScreenEffects, settings.GameFrames, settings.Rotation, settings.GameMode, settings.ClaudeAuto, settings.SteamAuto,
    RemoteAddress = settings.Remote ? Remote.Address() : "", PairCode = settings.Remote ? pairing.Code : "",
    Phones = settings.Phones.Select(p => new { p.Id, p.Name, p.Added }),
};
app.MapGet("/api/settings", () => Results.Json(SettingsState(), Engine.Json));
void Change(SettingsChange body)
{
    if (body.Autostart is { } autostart) Autostart.Set(autostart);
    if (body.StartInTray is { } hidden) { settings.StartInTray = hidden; settings.Save(); }
    if (body.CarouselSeconds is { } seconds)
    {
        if (seconds != 0 && (seconds < switcher.Fastest || seconds > 3600)) throw new ArgumentException("Недопустимый интервал");
        settings.CarouselSeconds = seconds;
        settings.Save();
    }
    if (body.PcThemes is { } pc && pc != settings.PcThemes)
    {
        settings.PcThemes = pc;
        settings.Save();
        if (pc) { themesRetry = DateTime.MinValue; Themes(); }
        else if (screen.Live is { Source: ThemePicture.Source }) screen.StopLive();
    }
    if (body.City is { } city)
    {
        if (city.Length > 60) throw new ArgumentException("Слишком длинное название города");
        settings.City = MiniScreen.Sensors.WeatherSensor.City = city.Trim();
        settings.Save();
    }
    if (body.Animate is { } animate) { settings.Animate = animate; settings.Save(); }
    if (body.ScreenEffects is { } effects) { settings.ScreenEffects = effects; settings.Save(); }
    if (body.ClaudeAuto is { } auto) { settings.ClaudeAuto = auto; settings.Save(); }
    if (body.SteamAuto is { } steam) { settings.SteamAuto = steam; settings.Save(); }
    if (body.Rotation is { } rotation)
    {
        if (rotation is not (0 or 90 or 180 or 270)) throw new ArgumentException("Поворот: 0, 90, 180 или 270");
        settings.Rotation = rotation; settings.Save();
    }
    if (body.GameFrames is { } frames) { settings.GameFrames = frames is 0 or 30 ? frames : 15; settings.Save(); }
    if (body.GameMode is { } gaming) { settings.GameMode = game.Enabled = gaming; settings.Save(); }
    if (body.Slide is { } slide) { settings.Slide = slide; settings.Save(); }
    if (body.CpuAlert is { } cpuAlert) { settings.CpuAlert = engine.CpuAlert = Math.Clamp(cpuAlert, 0, 120); settings.Save(); }
    if (body.GpuAlert is { } gpuAlert) { settings.GpuAlert = engine.GpuAlert = Math.Clamp(gpuAlert, 0, 120); settings.Save(); }
    if (body.Scenes is { } scenes)
    {
        if (scenes.Count > 20 || scenes.Any(s => s is null || s.Name is null || s.Name.Length > 40 || s.From is null || s.To is null
                || s.App is null || s.App.Length > 100 || s.Themes is null || s.Brightness is < -1 or > 100))
            throw new ArgumentException("Недопустимая сцена");
        settings.Scenes = scenes;
        settings.Save();
    }
    if (body.Remote is { } on && on != settings.Remote) { settings.Remote = on; settings.Save(); ApplyRemote(); }
    if (body.LiveFps is { } fps)
    {
        if (!FrameRate.Choices.Contains(fps)) throw new ArgumentException("Недопустимое число кадров");
        settings.LiveFps = fps;
        settings.Save();
    }
    if (body.HiddenThemes is { } removed)
        settings.HiddenThemes = removed.Where(id => engine.Layouts.All.Any(l => l.Id == id)).Distinct().ToList();
    if (body.CarouselSkip is { } skip)
    {
        settings.CarouselSkip = skip.Where(id => engine.Layouts.All.Any(l => l.Id == id)).Distinct().ToList();
        settings.Save();
    }
}
app.MapPost("/api/settings", async (HttpRequest request) =>
{
    Change(await Body<SettingsChange>(request));
    return Results.Json(SettingsState(), Engine.Json);
});
app.MapPost("/api/phones", async (HttpRequest request) =>
{
    var body = await Body<ScreenAction>(request);
    switch (body.Action)
    {
        case "code": pairing.NewCode(); break;
        case "remove": pairing.Remove(body.Value ?? ""); break;
        default: throw new ArgumentException("Неизвестное действие");
    }
    return Results.Json(SettingsState(), Engine.Json);
});
app.MapGet("/api/update", () => Results.Json(updater.State, Engine.Json));
app.MapPost("/api/update", async (HttpRequest request) =>
{
    var body = await Body<ScreenAction>(request);
    try
    {
        switch (body.Action)
        {
            case "check": await updater.Check(); break;
            case "install": await updater.Install(); app.Lifetime.StopApplication(); break;
            case "rollback": updater.RollBack(); app.Lifetime.StopApplication(); break;
            default: throw new ArgumentException("Неизвестное действие");
        }
    }
    catch (Exception e) when (e is System.Net.Http.HttpRequestException or System.Threading.Tasks.TaskCanceledException)
    {
        throw new ArgumentException("Не получилось связаться с GitHub");
    }
    return Results.Json(updater.State, Engine.Json);
});
app.MapGet("/api/health", () => Results.Json(watchdog.Current, Engine.Json));

// Сценки поверх темы идут, только когда темы рисует компьютер.
var fonts = new SceneFonts(Path.Combine(root, "web", "fonts"));
bool Perform(Func<Effect> make)
{
    if (screen.Live is not { Source: ThemePicture.Source }) return false;
    if (engine.Effect is null) engine.Effect = make();
    return true;
}
var stages = Modules.Load<IScene>();
IScene? Stage(string id) => stages.FirstOrDefault(s => s.Id == id);
// Компьютер выключается: прощаемся и гасим экран. Дольше пяти секунд Windows ждать не станет.
Effect? farewell = null;
void Ending()
{
    if (!screen.Connected) return;
    if (Stage(settings.Farewell) is { } last && screen.Live is { Source: ThemePicture.Source })
    {
        farewell = last.Make("", fonts, hold: true);
        engine.Effect = farewell;
        farewell.Wait(TimeSpan.FromSeconds(4.4));
    }
    screen.SetBrightness(0);
    Thread.Sleep(150); // команда должна успеть уйти по кабелю
}

// ── игровой режим ──
game.Started += (info, last) =>
{
    if (engine.Layouts.All.Any(l => l.Id == "gamemode")) switcher.Override("gamemode");
    Perform(() => new GameIntro(info, last));
};
game.Ended += (info, stats, before, frames) =>
{
    switcher.Override(null);
    if (stats is not null) Perform(() => new GameSummary(info, stats, before, frames));
};
engine.Enrich = game.Update;
engine.Enriched = game.Flush;

// Показ прогрева для глаз: POST /api/demo?seconds=90, seconds=0 останавливает.
app.MapPost("/api/demo", (int seconds) => { engine.Demo(seconds); return Results.Ok(); });

// Счётчики для поиска утечек: что занимает память самой программы.
app.MapGet("/api/memory", () =>
{
    using var me = Process.GetCurrentProcess();
    var gc = GC.GetGCMemoryInfo();
    return Results.Json(new
    {
        PrivateMb = me.PrivateMemorySize64 >> 20,
        ManagedMb = GC.GetTotalMemory(false) >> 20,
        CommittedMb = gc.TotalCommittedBytes >> 20,
        FragmentedMb = gc.FragmentedBytes >> 20,
        Gen0 = GC.CollectionCount(0), Gen2 = GC.CollectionCount(2),
        Handles = me.HandleCount, Threads = me.Threads.Count,
        Gdi = GuiResources(me.Handle, 0), User = GuiResources(me.Handle, 1),
        Cpu = me.TotalProcessorTime.TotalSeconds,
    }, Engine.Json);
});
[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetGuiResources")]
static extern int GuiResources(IntPtr process, int what);

// ── раздел «Оформление» ──
app.MapGet("/api/gallery", () =>
{
    engine.Layouts.Rescan(); // новый файл темы сразу становится карточкой
    return Results.Json(new
    {
        switcher.Shown, settings.Farewell, settings.SecretScene,
        Themes = engine.Layouts.All.Where(l => !settings.HiddenThemes.Contains(l.Id)).Select(l => new { l.Id, l.Layout.Title, l.Layout.About }),
        Scenes = stages.Select(s => new { s.Id, s.Title, s.About, s.Farewell, s.Poster }),
    }, Engine.Json);
});
void GalleryDo(ScreenAction body)
{
    var id = body.Value ?? "";
    switch (body.Action)
    {
        case "farewell": // выбрать прощание
            if (id.Length > 0 && Stage(id) is not { Farewell: true }) throw new ArgumentException("Нет такого прощания");
            settings.Farewell = id; settings.Save();
            break;
        case "secret": // какая сценка идёт по секретному слову
            if (Stage(id) is not { Farewell: false }) throw new ArgumentException("Нет такой сценки");
            settings.SecretScene = id; settings.Save();
            break;
        case "play": // показать сценку на экране
            var stage = Stage(id == "secret" ? settings.SecretScene : id) ?? throw new ArgumentException("Нет такой сценки");
            if (!Perform(() => stage.Make(settings.SecretText, fonts, hold: false)))
                throw new ArgumentException("Сначала подключите экран и включите «Темы рисует компьютер»");
            break;
        default: throw new ArgumentException("Неизвестное действие");
    }
}
app.MapPost("/api/gallery", async (HttpRequest request) =>
{
    GalleryDo(await Body<ScreenAction>(request));
    return Results.Ok();
});

// Живые превью: небольшая картинка с ходом анимации. Окно просит следующий кадр, только пока на него смотрят.
var previewClock = Stopwatch.StartNew();
var previewEffects = new Dictionary<string, (string Text, Effect Effect, double Seconds)>();
IResult Small(HttpContext context, Bitmap picture, int width)
{
    using var small = new Bitmap(width, width * picture.Height / picture.Width, PixelFormat.Format24bppRgb);
    using (var g = Graphics.FromImage(small))
    {
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
        g.DrawImage(picture, 0, 0, small.Width, small.Height);
    }
    var stream = new MemoryStream();
    using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L) } };
    small.Save(stream, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), quality);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Bytes(stream.ToArray(), "image/jpeg");
}
IResult ThemeJpg(HttpContext context, string id, int? w)
{
    using var bitmap = engine.Render(engine.PreviewCopy(id), time: previewClock.Elapsed.TotalSeconds + 1);
    return Small(context, bitmap, Math.Clamp(w ?? 480, 160, 1024));
}
app.MapGet("/preview.jpg", ThemeJpg);
IResult SceneJpg(HttpContext context, string id, double t, int? w)
{
    var stage = Stage(id) ?? throw new ArgumentException("Нет такой сценки");
    using var theme = engine.Render(engine.Layouts.Get(switcher.Shown));
    using var under = new Bitmap(theme, FrameCodec.Width, FrameCodec.Height);
    var area = new Rectangle(0, 0, under.Width, under.Height);
    var frame = new byte[area.Width * area.Height * 4];
    var bits = under.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
    System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, frame, 0, frame.Length);
    under.UnlockBits(bits);
    lock (previewEffects)
    {
        if (!previewEffects.TryGetValue(id, out var made) || made.Text != settings.SecretText)
        {
            var effect = stage.Make(settings.SecretText, fonts, hold: false);
            previewEffects[id] = made = (settings.SecretText, effect, effect.Seconds);
        }
        made.Effect.Draw((byte[])frame.Clone(), frame, double.IsFinite(t) ? Math.Clamp(t, 0, made.Seconds) : 0);
    }
    bits = under.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
    System.Runtime.InteropServices.Marshal.Copy(frame, 0, bits.Scan0, frame.Length);
    under.UnlockBits(bits);
    return Small(context, under, Math.Clamp(w ?? 480, 160, 1024));
}
app.MapGet("/scene.jpg", SceneJpg);

// ── пульт с телефона ──
object PhoneState()
{
    var data = engine.Data;
    object? Read(string key) => data.TryGetValue(key, out var v) ? v : null;
    return new
    {
        switcher.Shown, OnScreen = OnScreen(), screen.Connected,
        Pc = new
        {
            CpuTemp = Read("cpu.temp"), CpuLoad = Read("cpu.load"), GpuTemp = Read("gpu.temp"), GpuLoad = Read("gpu.load"),
            Ram = Read("ram.load"), Fps = Read("game.fps"), Game = Read("game.title"), Cpu = Read("cpu.name"), Gpu = Read("gpu.name"),
        },
        Themes = engine.Layouts.All.Where(l => !settings.HiddenThemes.Contains(l.Id)).Select(l => new { l.Id, l.Layout.Title, l.Layout.About }),
        Scenes = stages.Select(s => new { s.Id, s.Title, s.About, s.Farewell, s.Poster }),
        settings.Farewell, settings.SecretScene, settings.Brightness, settings.CarouselSeconds, settings.CarouselSkip,
        settings.Rotation, settings.Animate, settings.Slide, settings.GameMode, settings.GameFrames, settings.ClaudeAuto, settings.SteamAuto,
        settings.CpuAlert, settings.GpuAlert,
    };
}
// Только этот список: автозапуск, сам пульт, файлы и второй монитор с телефона не трогаются.
var darkened = false;
void PhoneDo(string action, string value)
{
    switch (action)
    {
        case "next": Step(1); break;
        case "tv" or "monitor": Act(action); break;
        case "theme":
            // Когда темы хранит сам экран, выбор пишет на его карту: с телефона этого не делаем.
            if (!settings.PcThemes) throw new ArgumentException("Сначала включите «Темы рисует компьютер»");
            ScreenDo(new ScreenAction("upload", value)); break;
        case "light":
            var light = int.Parse(value) is var asked && asked <= 0 ? 0 : Math.Clamp(asked, 5, 100);
            screen.SetBrightness(light);
            if (light > 0) { settings.Brightness = light; settings.Save(); }
            break;
        case "message": engine.SetMessage(value.Length > 120 ? value[..120] : value); break;
        case "connect": Connect(true); break;
        case "farewell" or "secret" or "play": GalleryDo(new ScreenAction(action, value)); break;
        case "carouselSkip": // value: имя темы; повторно — вернуть в карусель
            var skip = settings.CarouselSkip.Contains(value) ? settings.CarouselSkip.Where(id => id != value) : settings.CarouselSkip.Append(value);
            Change(Field(action, new JsonArray(skip.Select(id => (JsonNode)id!).ToArray())));
            break;
        case "carouselSeconds" or "rotation" or "gameFrames" or "cpuAlert" or "gpuAlert":
            Change(Field(action, int.Parse(value)));
            break;
        case "animate" or "slide" or "gameMode" or "claudeAuto" or "steamAuto":
            Change(Field(action, value == "true"));
            break;
        default: throw new ArgumentException("Неизвестное действие");
    }
    SettingsChange Field(string name, JsonNode? node) => new JsonObject { [name] = node }.Deserialize<SettingsChange>(Engine.Json)!;
}
remote = new Remote(new RemoteActions(PhoneState, PhoneDo, ThemeJpg, SceneJpg), pairing, Path.Combine(root, "web", "remote.html"));
using var remoteServer = remote;
ApplyRemote();

// Следующая или предыдущая тема по кругу. Служебные и убранные пользователем (HiddenThemes) пропускаются.
void Step(int by)
{
    var ids = engine.Layouts.All.Select(l => l.Id)
        .Where(id => id is not ("gamemode" or "steam" or "vertical") && !settings.HiddenThemes.Contains(id)).ToList();
    if (ids.Count == 0) return;
    var at = ids.IndexOf(switcher.Shown);
    var id = ids[at < 0 ? (by > 0 ? 0 : ids.Count - 1) : (at + by + ids.Count) % ids.Count];
    engine.Back = by < 0;
    Act("theme:" + id);
    engine.SetMessage($"{ids.IndexOf(id) + 1} из {ids.Count}: {engine.Layouts.Get(id).Title}"); // чтобы тему можно было назвать
}

// Клавиши нампада и голосовые команды: действия у них общие.
void Act(string action)
{
    try
    {
        if (action is "tv" or "monitor")
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // Сначала будим телевизор и выбираем вход: потом Windows увидит его и переведёт картинку.
                    // Сколько занял каждый шаг, видно в data/log.txt.
                    var clock = Stopwatch.StartNew();
                    var note = action == "tv" ? SonyTv.Wake(settings) : "";
                    var woke = clock.Elapsed.TotalSeconds;
                    // Телевизор не подтвердил, что показывает компьютер: монитор не гасим.
                    if (note.Length > 0) { engine.SetMessage(note.Length <= 120 ? note : note[..120]); return; }
                    var switched = Displays.Switch(action == "tv", settings, settings.Save);
                    for (var i = 0; action == "tv" && settings.TvKey.Length > 0 && i < 10 && switched.StartsWith("Телевизор не найден"); i++)
                    {
                        System.Threading.Thread.Sleep(1000);
                        switched = Displays.Switch(true, settings, settings.Save);
                    }
                    Console.Error.WriteLine($"Переключение «{action}»: телевизор готов за {woke:F1} с, картинка и звук за {clock.Elapsed.TotalSeconds - woke:F1} с");
                    // Картинка вернулась на монитор: телевизор уводим на его домашний экран.
                    if (action == "monitor") SonyTv.Home(settings);
                    engine.SetMessage(switched);
                }
                catch (InvalidOperationException e) { engine.SetMessage(e.Message); }
            });
        else if (action is "next" or "prev") Step(action == "next" ? 1 : -1);
        else if (action == "light")
        {
            darkened = !darkened;
            screen.SetBrightness(darkened ? 0 : settings.Brightness);
        }
        else if (action == "secret")
        {
            if (!Perform(() => (Stage(settings.SecretScene) ?? stages.First(s => !s.Farewell)).Make(settings.SecretText, fonts, hold: false))) engine.SetMessage(settings.SecretText);
        }
        else if (action.StartsWith("theme:"))
        {
            var id = action[6..];
            engine.Layouts.Get(id);
            // Выбрали сами (клавиша, голос, телефон): это важнее самопоказа Claude, Steam и карусели на 20 секунд.
            asked = (id, DateTime.UtcNow.AddSeconds(20));
            if (settings.PcThemes) switcher.Show(id);
            else if (screen.Themes.FirstOrDefault(t => t.EndsWith($"/{ScreenLink.Slot(LayoutStore.ScreenName(id))}.Theme")) is { } path)
            { screen.SelectTheme(path); switcher.Chosen(path); }
        }
    }
    catch (Exception e) { Console.Error.WriteLine($"Команда {action}: {e.Message}"); }
}
Tray? icon = null;
IReadOnlyList<string> busyKeys = Array.Empty<string>();
void ApplyKeys() => busyKeys = icon?.SetHotkeys(settings.KeysOn ? settings.Keys : new(), Act) ?? busyKeys;

// Открыть окно программы на нужном месте: пока есть только «tv» (карточка телевизора).
app.MapPost("/api/window", (string section) =>
{
    if (section is not "tv") throw new ArgumentException("Нет такого раздела");
    icon?.Open(section);
    return Results.Ok();
});

// Что на самом деле слушать вместо секретного слова (см. Voice/Spelling.cs).
(string Secret, string Note) secretHeard = ("", "");
// Голос: распознанная фраза делает то же, что клавиши, плюс вопросы про Claude и загрузку.
(string Action, string Understood) Say(string phrase)
{
    var themes = engine.Layouts.All.Where(l => l.Id is not ("gamemode" or "steam" or "claude" or "vertical"))
        .Select(l => (l.Id, l.Layout.Title)).ToList();
    var programs = PcControl.Programs(settings.VoicePrograms);
    var action = VoiceCommands.Parse(phrase, themes, secretHeard.Secret, settings.Keys, programs.Keys);
    if (action is "tv" or "monitor")
    {
        Act(action);
        return (action, action == "tv" ? "экран на телевизор" : "экран на монитор");
    }
    if (action is not null && PcControl.Do(action, programs) is { } told)
    {
        engine.SetMessage(told);
        return (action, told);
    }
    var understood = action switch
    {
        null => "",
        "next" => "следующая тема",
        "light" => "подсветка вкл/выкл",
        "secret" => "секретное слово",
        "claude" => "экран Claude",
        "steam" => "загрузка Steam",
        "left" => "сколько осталось",
        _ => "тема «" + engine.Layouts.Get(action[6..]).Title + "»",
    };
    void Show(string id) => asked = (id, DateTime.UtcNow.AddSeconds(20));
    switch (action)
    {
        case null: break;
        case "claude": Show("claude"); break;
        case "steam": Show("steam"); break;
        case "left":
            if (engine.Data.ContainsKey("steam.state")) Show("steam");
            else if (engine.Data.ContainsKey("claude.state")) Show("claude");
            else engine.SetMessage("Сейчас ничего не качается");
            break;
        default:
            if (action.StartsWith("theme:")) Show(action[6..]);
            else if (action == "next") asked = default;
            Act(action);
            break;
    }
    return (action ?? "", understood);
}
using var voice = new VoiceControl(Path.Combine(home, "data", "voice"), phrase => Say(phrase));
void ApplyVoice()
{
    secretHeard = voice.Secret(settings.SecretWord);
    voice.Apply(new VoiceSetup(settings.VoiceMode, settings.VoiceKey switch { "ScrollLock" => 0x91, "Pause" => 0x13, "Num0" => 0x60, _ => 0xA3 },
    settings.WakeWord, VoiceCommands.Phrases(engine.Layouts.All.Select(l => l.Layout.Title), settings.WakeWord, secretHeard.Secret,
            PcControl.Programs(settings.VoicePrograms).Keys)));
}

var voiceKeys = new[] { ("RightCtrl", "Правый Ctrl"), ("ScrollLock", "Scroll Lock"), ("Pause", "Pause"), ("Num0", "Нампад 0") };
object ControlState() => new
{
    settings.KeysOn, settings.Keys, settings.VoiceMode, settings.VoiceKey, settings.SecretWord, SecretNote = secretHeard.Note, settings.SecretText, settings.WakeWord, settings.VoicePrograms, Busy = busyKeys,
    VoiceModel = voice.HasModel, VoiceState = voice.State, VoiceLast = voice.Last,
    VoiceKeys = voiceKeys.Select(k => new { Value = k.Item1, Title = k.Item2 }),
};
app.MapGet("/api/control", () => Results.Json(ControlState(), Engine.Json));
app.MapPost("/api/control", async (HttpRequest request) =>
{
    var body = await Body<ControlChange>(request);
    if (body.Keys is { } keys)
    {
        if (keys.Any(k => !Hotkeys.Codes.ContainsKey(k.Key) || k.Value is null || k.Value.Length > 40))
            throw new ArgumentException("Недопустимая клавиша");
        settings.Keys = keys;
    }
    if (body.KeysOn is { } on) settings.KeysOn = on;
    if (body.VoiceMode is { } mode)
        settings.VoiceMode = mode is "off" or "key" or "always" ? mode : throw new ArgumentException("Нет такого режима");
    if (body.VoiceKey is { } key)
        settings.VoiceKey = voiceKeys.Any(k => k.Item1 == key) ? key : throw new ArgumentException("Нет такой клавиши");
    if (body.SecretWord is { Length: <= 40 } word) settings.SecretWord = word.Trim();
    if (body.VoicePrograms is { Length: <= 4000 } list) settings.VoicePrograms = list;
    if (body.WakeWord is { } wake)
        settings.WakeWord = wake.Trim() is { Length: > 1 and <= 30 } name ? name : throw new ArgumentException("Слово-обращение: от 2 до 30 букв");
    if (body.SecretText is { Length: <= 80 } text) settings.SecretText = text.Trim();
    settings.Save();
    if (body.Keys is not null || body.KeysOn is not null) ApplyKeys();
    if (body.VoiceMode is not null || body.VoiceKey is not null || body.WakeWord is not null || body.SecretWord is not null || body.VoicePrograms is not null) ApplyVoice();
    return Results.Json(ControlState(), Engine.Json);
});
// Телевизор Sony: настройка из окна программы. Сам ключ обратно не отдаётся.
object TvState(SonyTv.State tv) => new { tv.Model, tv.Power, tv.Inputs, tv.Error, settings.TvHdmi, HasKey = settings.TvKey.Length > 0 };
app.MapGet("/api/tv", () => Results.Json(TvState(SonyTv.Check(settings)), Engine.Json));
app.MapPost("/api/tv", async (HttpRequest request) =>
{
    var body = await Body<TvChange>(request);
    if (body.Key is { Length: <= 64 } key) settings.TvKey = key.Trim();
    if (body.Hdmi is >= 0 and <= 8) settings.TvHdmi = body.Hdmi.Value;
    settings.Save();
    // Проба без переключения картинки: включить телевизор и открыть вход.
    if (body.Test == true && SonyTv.Wake(settings) is { Length: > 0 } why) return Results.Json(TvState(SonyTv.Check(settings) with { Error = why }), Engine.Json);
    if (body.Home == true && SonyTv.Home(settings) is { Length: > 0 } failed) return Results.Json(TvState(SonyTv.Check(settings) with { Error = failed }), Engine.Json);
    return Results.Json(TvState(SonyTv.Check(settings)), Engine.Json);
});
// Только для глазика в окне программы на этом ПК. В пульте телефона и в журнале ключа нет.
app.MapGet("/api/tv/key", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Json(new { Key = settings.TvKey }, Engine.Json);
});
// Проверка команды текстом, тем же путём, что и услышанная.
app.MapPost("/api/voice", async (HttpRequest request) =>
{
    var body = await Body<MessageBody>(request);
    return Results.Json(new { understood = Say(body.Text ?? "").Understood }, Engine.Json);
});
app.MapPost("/api/voice/model", () =>
{
    voice.Download();
    return Results.Json(ControlState(), Engine.Json);
});

app.Start(); // если порт занят, упадём здесь, до значка в трее
using (var tray = new Tray(root, new TrayActions(
    Url, Path.Combine(home, "data", "window"), () => screen.Connected, () => Connect(!screen.Connected), switcher.Skip,
    () => settings.StartInTray, value => { settings.StartInTray = value; settings.Save(); },
    () => app.Lifetime.StopApplication(), Ending)))
{
    icon = tray;
    ApplyKeys();
    ApplyVoice();
    Console.WriteLine($"Мини-PC Монитор: {Url}");
    if (!args.Contains("--tray") && !args.Contains("--no-browser") && !settings.StartInTray) tray.Open();
    var waiting = ThreadPool.RegisterWaitForSingleObject(openSignal, (_, _) => tray.Open(), null, Timeout.Infinite, false);
    app.WaitForShutdown();
    waiting.Unregister(null);
}
if (farewell is null) switcher.Restore(); // после прощания экран остаётся погашенным
screen.Disconnect();
if (settings.SecondScreen) VirtualMonitor.Detach(); // при следующем запуске включим снова
return 0;

internal sealed record ScreenAction(string Action, string? Value, bool Sound = false);
internal sealed record MessageBody(string? Text, string? From);
internal sealed record TvChange(string? Key, int? Hdmi, bool? Test, bool? Home);
internal sealed record ControlChange(bool? KeysOn, Dictionary<string, string>? Keys, string? VoiceMode, string? VoiceKey, string? SecretWord, string? SecretText, string? WakeWord, string? VoicePrograms);
internal sealed record SettingsChange(bool? Autostart, bool? StartInTray, int? CarouselSeconds, string[]? CarouselSkip, string[]? HiddenThemes, int? LiveFps, bool? PcThemes, bool? Slide, int? CpuAlert, int? GpuAlert, List<Scene>? Scenes, bool? Remote, string? City, bool? Animate, int? GameFrames, bool? GameMode, bool? ClaudeAuto, bool? SteamAuto, int? Rotation, bool? ScreenEffects);
