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

Console.WriteLine("Предпросмотр: http://127.0.0.1:5599");
app.Run();
