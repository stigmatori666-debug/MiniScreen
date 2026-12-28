using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MiniScreen.Core;

namespace MiniScreen.App;

/// <summary>Привязанный телефон. Самого ключа у программы нет, только его отпечаток.</summary>
public sealed record Phone(string Id, string Name, string Hash, DateTime Added);

/// <summary>Что пульт умеет делать с программой; редактор и остальные функции из сети недоступны.</summary>
public sealed record RemoteActions(
    Func<object> State, Action<string, string> Do,
    Func<HttpContext, string, int?, IResult> Theme, Func<HttpContext, string, double, int?, IResult> Scene);

public sealed record RemoteCommand(string? Action, string? Value);

public sealed record PairRequest(string? Code, string? Name);

/// <summary>Привязка телефонов по коду с экрана компьютера.</summary>
public sealed class Pairing
{
    private const int Tries = 5;
    private readonly Settings _settings;
    private readonly Action _save;
    private readonly object _lock = new();
    private string _code = "";
    private DateTime _until;
    private int _left;

    public Pairing(Settings settings, Action save) => (_settings, _save) = (settings, save);

    /// <summary>Действующий код или пустая строка.</summary>
    public string Code { get { lock (_lock) return DateTime.UtcNow < _until && _left > 0 ? _code : ""; } }

    public string NewCode()
    {
        lock (_lock)
        {
            (_until, _left) = (DateTime.UtcNow.AddMinutes(5), Tries);
            return _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        }
    }

    /// <summary>Ключ для телефона или null, если код неверный или устарел. Код одноразовый.</summary>
    public string? Pair(string code, string name)
    {
        lock (_lock)
        {
            if (Code.Length == 0) return null;
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_code)))
            {
                _left--; // пять промахов, и код пропадает
                return null;
            }
            _left = 0;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            name = new string(name.Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
            var phone = new Phone(Convert.ToHexString(RandomNumberGenerator.GetBytes(4)), name.Length > 0 ? name : "Телефон", Hash(token), DateTime.Now);
            // Новый список вместо правки старого: его в это время могут читать.
            _settings.Phones = _settings.Phones.TakeLast(9).Append(phone).ToList();
            _save();
            return token;
        }
    }

    public bool Allows(string token)
    {
        if (token.Length is 0 or > 100) return false;
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        return _settings.Phones.Any(p => CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(p.Hash)));
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _settings.Phones = _settings.Phones.Where(p => p.Id != id).ToList();
            _save();
        }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>
/// Пульт с телефона: отдельный маленький сервер в домашней сети, выключен по умолчанию.
/// Пускает только привязанные по коду телефоны и только из домашней сети.
/// </summary>
public sealed class Remote : IDisposable
{
    public const int Port = 5600;

    private readonly RemoteActions _actions;
    private readonly Pairing _pairing;
    private readonly string _page;
    private WebApplication? _app;

    public Remote(RemoteActions actions, Pairing pairing, string page) => (_actions, _pairing, _page) = (actions, pairing, page);

    /// <summary>Адрес из домашней сети (или этот же компьютер). Из интернета сюда не пускаем.</summary>
    public static bool IsHome(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return address.IsIPv6LinkLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>Адрес этого компьютера в домашней сети: его набирают на телефоне, если поиск не нашёл.</summary>
    public static string Address() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && IsHome(a))?.ToString() ?? "";

    public void Start(string host = "0.0.0.0")
    {
        Stop();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseSetting("urls", $"http://{host}:{Port}");
        // Проверка ContentLength ниже не видит запросы «по частям», поэтому предел есть и у самого сервера.
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 4096);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var origin = request.Headers.Origin.ToString();
            // Адрес вместо имени в Host не даёт чужому сайту достучаться через подмену DNS.
            if (!IsHome(context.Connection.RemoteIpAddress) || !IPAddress.TryParse(request.Host.Host, out _) ||
                (origin.Length > 0 && origin != $"http://{request.Host}") || request.ContentLength > 4096)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var open = request.Path == "/" || request.Path == "/hello" || request.Path == "/pair";
            if (!open && !_pairing.Allows(request.Headers["X-Token"].ToString()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            try { await next(); }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or IOException or JsonException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(e.Message);
            }
        });
        app.MapGet("/", () => Results.Content(File.ReadAllText(_page), "text/html; charset=utf-8"));
        app.MapGet("/hello", () => Results.Json(new { app = "MiniScreen" }));
        app.MapPost("/pair", async (HttpRequest request) =>
        {
            var body = await request.ReadFromJsonAsync<PairRequest>() ?? throw new ArgumentException("Пустой запрос");
            var token = _pairing.Pair(body.Code ?? "", body.Name ?? "");
            if (token is not null) return Results.Json(new { token });
            await System.Threading.Tasks.Task.Delay(1000); // перебирать коды незачем
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        });
        app.MapGet("/api", () => Results.Json(_actions.State(), Engine.Json));
        app.MapPost("/api", async (HttpRequest request) =>
        {
            var command = await request.ReadFromJsonAsync<RemoteCommand>() ?? throw new ArgumentException("Пустой запрос");
            _actions.Do(command.Action ?? "", command.Value ?? "");
            return Results.Json(_actions.State(), Engine.Json);
        });
        app.MapGet("/preview.jpg", (HttpContext context, string id, int? w) => _actions.Theme(context, id, w));
        app.MapGet("/scene.jpg", (HttpContext context, string id, double t, int? w) => _actions.Scene(context, id, t, w));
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
}
