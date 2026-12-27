using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>
/// Погода с open-meteo.com (бесплатно, без ключа). Пока город не указан в настройках, в сеть не ходим.
/// Наружу уходит только название города и его координаты.
/// </summary>
public sealed class WeatherSensor : ISensor
{
    /// <summary>Город из настроек программы.</summary>
    public static volatile string City = "";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly object _lock = new();
    private Dictionary<string, object> _values = new();
    private string _city = "";
    private DateTime _next, _fetched;
    private bool _busy;

    public void Read(IDictionary<string, object> data)
    {
        var city = City.Trim();
        if (city.Length == 0) return;
        lock (_lock)
        {
            if (city != _city) (_city, _values, _next) = (city, new(), DateTime.MinValue);
            if (!_busy && DateTime.UtcNow >= _next) { _busy = true; _ = Task.Run(() => Fetch(city)); }
            if (DateTime.UtcNow - _fetched > TimeSpan.FromHours(2)) return; // старую погоду не показываем
            foreach (var (key, value) in _values) data[key] = value;
        }
    }

    private async Task Fetch(string city)
    {
        var next = TimeSpan.FromMinutes(2); // после неудачи пробуем снова скоро
        try
        {
            using var found = JsonDocument.Parse(await Http.GetStringAsync(
                "https://geocoding-api.open-meteo.com/v1/search?count=1&language=ru&name=" + Uri.EscapeDataString(city)));
            if (!found.RootElement.TryGetProperty("results", out var results)) throw new InvalidOperationException($"город «{city}» не найден");
            var place = results[0];
            var forecast = await Http.GetStringAsync(string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0:0.###}&longitude={1:0.###}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m&daily=temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto&wind_speed_unit=ms",
                place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble()));
            var values = Parse(forecast);
            values["weather.city"] = place.GetProperty("name").GetString() ?? city;
            lock (_lock) if (city == _city) (_values, _fetched) = (values, DateTime.UtcNow);
            next = TimeSpan.FromMinutes(15);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Console.Error.WriteLine($"Погода: {e.Message}");
        }
        finally
        {
            lock (_lock) (_busy, _next) = (false, city == _city ? DateTime.UtcNow + next : DateTime.MinValue);
        }
    }

    public static Dictionary<string, object> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var now = document.RootElement.GetProperty("current");
        var day = document.RootElement.GetProperty("daily");
        return new()
        {
            ["weather.temp"] = now.GetProperty("temperature_2m").GetSingle(),
            ["weather.feels"] = now.GetProperty("apparent_temperature").GetSingle(),
            ["weather.humidity"] = now.GetProperty("relative_humidity_2m").GetSingle(),
            ["weather.wind"] = now.GetProperty("wind_speed_10m").GetSingle(),
            ["weather.text"] = Describe(now.GetProperty("weather_code").GetInt32()),
            ["weather.max"] = day.GetProperty("temperature_2m_max")[0].GetSingle(),
            ["weather.min"] = day.GetProperty("temperature_2m_min")[0].GetSingle(),
        };
    }

    // Коды погоды ВМО.
    private static string Describe(int code) => code switch
    {
        0 => "Ясно", 1 => "В основном ясно", 2 => "Переменная облачность", 3 => "Пасмурно",
        45 or 48 => "Туман", >= 51 and <= 57 => "Морось", >= 61 and <= 67 => "Дождь",
        >= 71 and <= 77 => "Снег", >= 80 and <= 82 => "Ливень", 85 or 86 => "Снегопад",
        >= 95 => "Гроза", _ => " ",
    };
}
