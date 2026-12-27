using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MiniScreen.App;

/// <summary>Что пульт умеет делать с программой; редактор и остальные функции из сети недоступны.</summary>
public sealed record RemoteActions(
    Func<object> State, Action Next, Action<string> Theme, Action<int> Light, Action<string> Message);

public sealed record RemoteCommand(string Action, string? Value);

/// <summary>
/// Пульт с телефона: отдельный маленький сервер в домашней сети, выключен по умолчанию.
/// Пускает только по ссылке с секретным ключом.
/// </summary>
public sealed class Remote : IDisposable
{
    public const int Port = 5600;

    private readonly RemoteActions _actions;
    private WebApplication? _app;

    public Remote(RemoteActions actions) => _actions = actions;

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public static bool KeyMatches(string given, string key) => key.Length > 0 &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(key));

    /// <summary>Ссылка для телефона: адрес этого компьютера в домашней сети.</summary>
    public static string Link(string key)
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        return address is null ? "" : $"http://{address}:{Port}/?k={key}";
    }

    public void Start(string key, string host = "0.0.0.0")
    {
        Stop();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseSetting("urls", $"http://{host}:{Port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (!KeyMatches(context.Request.Query["k"].ToString(), key))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            try { await next(); }
            catch (Exception e) when (e is ArgumentException or FormatException or System.IO.IOException or System.Text.Json.JsonException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync(e.Message);
            }
        });
        app.MapGet("/", () => Results.Content(Page, "text/html; charset=utf-8"));
        app.MapGet("/api", () => Results.Json(_actions.State()));
        app.MapPost("/api", async (HttpRequest request) =>
        {
            var command = await request.ReadFromJsonAsync<RemoteCommand>() ?? throw new ArgumentException("Пустой запрос");
            var value = command.Value ?? "";
            switch (command.Action)
            {
                case "next": _actions.Next(); break;
                case "theme": _actions.Theme(value); break;
                case "light": _actions.Light(int.Parse(value)); break;
                case "message": _actions.Message(value); break;
                default: throw new ArgumentException("Неизвестное действие");
            }
            return Results.Ok();
        });
        app.Start();
        _app = app;
    }

    public void Stop()
    {
        if (_app is not { } app) return;
        _app = null;
        app.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        ((IDisposable)app).Dispose();
    }

    public void Dispose() => Stop();

    private const string Page = """
        <!DOCTYPE html><html lang="ru"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>Мини-экран</title>
        <style>
        body{margin:0;padding:16px;background:#111318;color:#e6e8ee;font:18px sans-serif}
        button,input{font:inherit;width:100%;box-sizing:border-box;margin:6px 0;padding:14px;border-radius:10px;border:1px solid #3b455c;background:#2a3142;color:inherit}
        button.on{background:#0f766e;border-color:#2dd4bf}
        </style></head><body>
        <h2>Мини-экран</h2>
        <button data-a="next">Следующая страница</button>
        <div id="themes"></div>
        <p>Яркость</p>
        <button data-a="light" data-v="5">Тускло</button><button data-a="light" data-v="30">Обычно</button><button data-a="light" data-v="100">Ярко</button><button data-a="light" data-v="0">Выключить подсветку</button>
        <p>Сообщение на экран</p>
        <input id="text" maxlength="120"><button id="send">Показать</button>
        <p id="note"></p>
        <script>
        const url = 'api' + location.search;
        async function act(action, value) {
          const r = await fetch(url, {method:'POST', headers:{'Content-Type':'application/json'}, body: JSON.stringify({action, value: String(value ?? '')})});
          document.getElementById('note').textContent = r.ok ? '' : 'Не получилось';
          load();
        }
        async function load() {
          const s = await (await fetch(url)).json();
          document.getElementById('themes').replaceChildren(...s.themes.map(t => {
            const b = document.createElement('button');
            b.textContent = t.title; b.className = t.id === s.shown ? 'on' : '';
            b.onclick = () => act('theme', t.id);
            return b;
          }));
        }
        for (const b of document.querySelectorAll('[data-a]')) b.onclick = () => act(b.dataset.a, b.dataset.v);
        document.getElementById('send').onclick = () => act('message', document.getElementById('text').value);
        load(); setInterval(load, 5000);
        </script></body></html>
        """;
}
