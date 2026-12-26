using System;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using MiniScreen.Core;
using MiniScreen.Device;

var root = Directory.GetCurrentDirectory();
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseSetting("urls", "http://127.0.0.1:5599");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
using var engine = new Engine(root);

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
    await next();
});

var web = new PhysicalFileProvider(Path.Combine(root, "web"));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = web });
app.UseStaticFiles(new StaticFileOptions { FileProvider = web });

app.MapGet("/frame.png", (HttpContext context) =>
{
    using var bitmap = engine.Render();
    var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Bytes(stream.ToArray(), "image/png");
});
app.MapGet("/api/theme", () => Results.Json(engine.Theme, Engine.Json));
app.MapGet("/api/data", () => Results.Json(engine.Data));
app.MapGet("/api/widgets", () => Results.Json(engine.WidgetTypes.ToArray()));
app.MapPost("/api/theme", async (HttpRequest request) =>
{
    if (!request.HasJsonContentType()) return Results.BadRequest("Нужен JSON");
    try
    {
        var theme = await JsonSerializer.DeserializeAsync<Theme>(request.Body, Engine.Json);
        engine.SaveTheme(theme!);
        return Results.Ok();
    }
    catch (Exception e) when (e is JsonException or ArgumentException) { return Results.BadRequest(e.Message); }
});

var screen = engine.Output<ScreenLink>();

// Шрифт берём из установленного PC Monitor (путь можно задать переменной MINIPC_FONT).
byte[] Font() => File.ReadAllBytes(Environment.GetEnvironmentVariable("MINIPC_FONT") ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    @"Downloads\PCMonitor_V2.25\PCMonitor_V2.25\fonts\Oswald-DemiBold.ttf"));
app.MapGet("/screen.theme", () => Results.Bytes(ScreenTheme.Load(root).Build(engine, Font()), "application/octet-stream"));
app.MapGet("/screen.png", () =>
{
    using var bitmap = ScreenTheme.Load(root).Preview(engine, Font());
    var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    return Results.Bytes(stream.ToArray(), "image/png");
});
object ScreenState() => new { screen.Connected, screen.Status, screen.Themes };
app.MapGet("/api/screen", () => Results.Json(ScreenState(), Engine.Json));
app.MapPost("/api/screen", async (HttpRequest request) =>
{
    if (!request.HasJsonContentType()) return Results.BadRequest("Нужен JSON");
    try
    {
        var body = await JsonSerializer.DeserializeAsync<ScreenAction>(request.Body, Engine.Json);
        switch (body!.Action)
        {
            case "connect": screen.Connect(); break;
            case "disconnect": screen.Disconnect(); break;
            case "theme": screen.SelectTheme(body.Value ?? ""); break;
            case "brightness": screen.SetBrightness(int.Parse(body.Value ?? "")); break;
            case "upload":
                var design = ScreenTheme.Load(root);
                screen.Upload(design.Name, design.Background.Width, design.Background.Height, design.Build(engine, Font()));
                break;
            default: return Results.BadRequest("Неизвестное действие");
        }
        return Results.Json(ScreenState(), Engine.Json);
    }
    catch (Exception e) when (e is JsonException or ArgumentException or FormatException) { return Results.BadRequest(e.Message); }
});

Console.WriteLine("Мини-PC Монитор: http://127.0.0.1:5599");
app.Run();

internal sealed record ScreenAction(string Action, string? Value);
