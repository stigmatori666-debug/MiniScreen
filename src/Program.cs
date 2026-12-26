using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using MiniScreen;
using MiniScreen.Core;
using MiniScreen.Device;

var root = Directory.GetCurrentDirectory();
if (args.Contains("--selftest")) return SelfTest.Run(root);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseSetting("urls", "http://127.0.0.1:5599");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
using var engine = new Engine(root);
var screen = engine.Output<ScreenLink>();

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

var images = Path.Combine(root, "assets", "images");

app.MapGet("/preview.png", (HttpContext context) =>
{
    using var bitmap = engine.Render(engine.Layout);
    var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Bytes(stream.ToArray(), "image/png");
});
app.MapGet("/api/layout", () => Results.Json(engine.Layout, Engine.Json));
app.MapPost("/api/layout", async (HttpRequest request) =>
{
    engine.SaveLayout(await Body<Layout>(request));
    return Results.Ok();
});
app.MapGet("/api/widgets", () => Results.Json(engine.Widgets.Values.Select(w => new
{
    w.Type, w.Title, Live = w is ILiveWidget, w.DefaultSize.W, w.DefaultSize.H, w.Fields,
}), Engine.Json));
app.MapGet("/api/data", () => Results.Json(engine.Data));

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
    engine.SetMessage((await Body<MessageBody>(request)).Text ?? "");
    var shown = engine.Layout.Widgets.Any(w => w.Type == "value" && w.Str("data", "") == "Message");
    return Results.Json(new { shown }, Engine.Json);
});

object ScreenState() => new { screen.Connected, screen.Status, screen.Themes };
app.MapGet("/api/screen", () => Results.Json(ScreenState(), Engine.Json));
app.MapPost("/api/screen", async (HttpRequest request) =>
{
    var body = await Body<ScreenAction>(request);
    switch (body.Action)
    {
        case "connect": screen.Connect(); break;
        case "disconnect": screen.Disconnect(); break;
        case "theme": screen.SelectTheme(body.Value ?? ""); break;
        case "brightness": screen.SetBrightness(int.Parse(body.Value ?? "")); break;
        case "upload":
            var layout = engine.Layout;
            var theme = ScreenTheme.Build(engine, layout, File.ReadAllBytes(Paint.FontPath));
            screen.Upload(ScreenTheme.Name, layout.Width, layout.Height, theme);
            break;
        default: throw new ArgumentException("Неизвестное действие");
    }
    return Results.Json(ScreenState(), Engine.Json);
});

Console.WriteLine("Мини-PC Монитор: http://127.0.0.1:5599");
app.Run();
return 0;

internal sealed record ScreenAction(string Action, string? Value);
internal sealed record MessageBody(string? Text);
