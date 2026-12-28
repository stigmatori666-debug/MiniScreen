using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace MiniScreen.App;

/// <summary>
/// Телевизор Sony BRAVIA в домашней сети: включить и выбрать нужный HDMI перед переключением картинки.
/// Нужны «Управление по IP» с общим ключом и «Удалённый запуск» на самом телевизоре. Ключ вписывает
/// пользователь в окне программы; он лежит только в настройках на этом компьютере.
/// </summary>
public static class SonyTv
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    public sealed record Input(int Port, string Title, bool Connected);
    public sealed record State(string Model, string Power, IReadOnlyList<Input> Inputs, string Error);

    /// <summary>
    /// Разбудить телевизор, открыть вход с компьютером и убедиться, что он его показывает.
    /// Пустая строка — получилось или телевизор не настроен; иначе причина, и картинку переключать нельзя.
    /// </summary>
    public static string Wake(Settings settings)
    {
        if (settings.TvKey.Length == 0) return "";
        try
        {
            var host = Host(settings) ?? throw new InvalidOperationException("телевизор не найден в сети");
            Call(host, "system", "getSystemInformation", settings.TvKey); // сразу видно, подходит ли ключ
            Call(host, "system", "setPowerStatus", settings.TvKey, new { status = true });
            if (settings.TvHdmi is not (> 0 and <= 8)) return "";
            var input = "extInput:hdmi?port=" + settings.TvHdmi;
            var why = "телевизор не открыл HDMI " + settings.TvHdmi;
            // Сразу после включения телевизор ещё не готов менять вход: пробуем несколько раз.
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    Call(host, "avContent", "setPlayContent", settings.TvKey, new { uri = input });
                    System.Threading.Thread.Sleep(700);
                    if (Call(host, "avContent", "getPlayingContentInfo", settings.TvKey)[0].GetProperty("uri").GetString() == input) return "";
                }
                catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException) { why = e.Message; }
                System.Threading.Thread.Sleep(1000);
            }
            throw new InvalidOperationException(why);
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            Console.Error.WriteLine($"Телевизор: {e.Message}");
            return "Телевизор: " + e.Message;
        }
    }

    /// <summary>
    /// Вернуть телевизор с компьютера на его домашний экран. Только если он сейчас показывает вход с компьютером:
    /// то, что смотрят на другом входе или в приложении, не прерываем.
    /// </summary>
    public static string Home(Settings settings)
    {
        if (settings.TvKey.Length == 0 || settings.TvHdmi is not (> 0 and <= 8)) return "";
        try
        {
            var host = Host(settings) ?? throw new InvalidOperationException("телевизор не найден в сети");
            string? shown;
            try { shown = Call(host, "avContent", "getPlayingContentInfo", settings.TvKey)[0].GetProperty("uri").GetString(); }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException) { return ""; } // выключен или уже в меню
            if (shown != "extInput:hdmi?port=" + settings.TvHdmi) return "";
            Press(host, settings.TvKey, "AAAAAQAAAAEAAABgAw=="); // кнопка Home пульта
            return "";
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Телевизор: {e.Message}");
            return "Телевизор: " + e.Message;
        }
    }

    // Нажатие кнопки пульта по сети.
    private static void Press(string host, string key, string code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{host}/sony/ircc")
        {
            Content = new StringContent("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">"
                + "<s:Body><u:X_SendIRCC xmlns:u=\"urn:schemas-sony-com:service:IRCC:1\"><IRCCCode>" + code + "</IRCCCode></u:X_SendIRCC></s:Body></s:Envelope>", Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPACTION", "\"urn:schemas-sony-com:service:IRCC:1#X_SendIRCC\"");
        request.Headers.TryAddWithoutValidation("X-Auth-PSK", key);
        using var response = Http.Send(request);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"кнопка пульта не принята ({(int)response.StatusCode})");
    }

    /// <summary>Для окна программы: что за телевизор, включён ли и какие у него входы.</summary>
    public static State Check(Settings settings)
    {
        var (model, power, inputs) = ("", "", new List<Input>());
        try
        {
            var host = Host(settings);
            if (host is null) return new("", "", inputs, "Телевизор Sony в сети не найден");
            model = Model(host) ?? "";
            if (settings.TvKey.Length == 0) return new(model, "", inputs, "Впишите общий ключ телевизора");
            Call(host, "system", "getSystemInformation", settings.TvKey); // без верного ключа телевизор откажет
            power = Call(host, "system", "getPowerStatus", settings.TvKey)[0].GetProperty("status").GetString() ?? "";
            foreach (var item in Call(host, "avContent", "getCurrentExternalInputsStatus", settings.TvKey)[0].EnumerateArray())
            {
                var uri = item.GetProperty("uri").GetString() ?? "";
                if (!uri.StartsWith("extInput:hdmi?port=") || !int.TryParse(uri[19..], out var port)) continue;
                var label = item.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "";
                var title = item.GetProperty("title").GetString() ?? $"HDMI {port}";
                inputs.Add(new(port, label.Length > 0 ? $"{title} ({label})" : title, item.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.True));
            }
            return new(model, power, inputs, "");
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return new(model, power, inputs, e.Message);
        }
    }

    private static JsonElement Call(string host, string service, string method, string key, object? argument = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{host}/sony/{service}")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { method, id = 1, version = "1.0", @params = argument is null ? Array.Empty<object>() : new[] { argument } }),
                Encoding.UTF8, "application/json"),
        };
        if (key.Length > 0) request.Headers.TryAddWithoutValidation("X-Auth-PSK", key);
        using var response = Http.Send(request);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("ключ не подошёл: на телевизоре нужно «Обычная и общий ключ» и тот же код");
        using var reply = JsonDocument.Parse(response.Content.ReadAsStream());
        if (reply.RootElement.TryGetProperty("error", out var error)) throw new InvalidOperationException($"{method}: {error}");
        return reply.RootElement.TryGetProperty("result", out var result) ? result.Clone() : default;
    }

    private static string? Model(string host)
    {
        try { return Call(host, "system", "getInterfaceInformation", "")[0].GetProperty("modelName").GetString(); }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException) { return null; }
    }

    // Адрес телевизору раздаёт роутер, и он может смениться: тогда обходим домашнюю сеть ещё раз.
    // Ключ отправляется только устройству, которое назвалось той же моделью.
    private static string? Host(Settings settings)
    {
        if (settings.TvHost.Length > 0 && Model(settings.TvHost) is { } now && (settings.TvModel.Length == 0 || now == settings.TvModel)) return settings.TvHost;
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { probe.Connect("192.0.2.1", 9); } catch (SocketException) { return null; } // пакет не уходит, только узнаём свой адрес
        var own = ((IPEndPoint)probe.LocalEndPoint!).Address.GetAddressBytes();
        var asked = Enumerable.Range(1, 254).Select(i => Task.Run(() =>
        {
            var host = $"{own[0]}.{own[1]}.{own[2]}.{i}";
            return (Host: host, Model: Model(host));
        })).ToArray();
        Task.WaitAll(asked);
        var found = asked.Select(t => t.Result).FirstOrDefault(r => r.Model is not null && (settings.TvModel.Length == 0 || r.Model == settings.TvModel));
        if (found.Model is null) return null;
        (settings.TvHost, settings.TvModel) = (found.Host, found.Model);
        settings.Save();
        return found.Host;
    }
}
