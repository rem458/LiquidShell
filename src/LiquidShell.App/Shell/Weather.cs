using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace LiquidShell.App.Shell;

/// <summary>Погода на день.</summary>
internal sealed record WeatherDay(DateOnly Date, int Code, float Max, float Min);

/// <summary>Погода сейчас и на ближайшие дни.</summary>
internal sealed record WeatherReport(string City, float Temperature, int Code, bool IsDay, IReadOnlyList<WeatherDay> Days);

/// <summary>
/// Погода от open-meteo.com: без ключа и учётной записи. Отправляется только название города,
/// которое пользователь ввёл в настройках, и найденные по нему координаты.
/// </summary>
internal static class Weather
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Запрашивает погоду. Медленно, вызывать в фоне.</summary>
    /// <returns>null, если такого города нет.</returns>
    public static WeatherReport? Read(string city)
    {
        var places = Get($"https://geocoding-api.open-meteo.com/v1/search?count=1&language={(Lang.IsRussian ? "ru" : "en")}&name={Uri.EscapeDataString(city)}");
        if (ParsePlace(places) is not { } place)
        {
            return null;
        }

        var (latitude, longitude) = (place.Latitude.ToString(CultureInfo.InvariantCulture), place.Longitude.ToString(CultureInfo.InvariantCulture));
        return ParseReport(place.Name, Get(
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&timezone=auto&forecast_days=5"
            + "&current=temperature_2m,weather_code,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min"));
    }

    internal static (string Name, double Latitude, double Longitude)? ParsePlace(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
        {
            return null;
        }

        var place = results[0];
        return (place.GetProperty("name").GetString() ?? "", place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble());
    }

    internal static WeatherReport ParseReport(string city, string json)
    {
        using var document = JsonDocument.Parse(json);
        var current = document.RootElement.GetProperty("current");
        var daily = document.RootElement.GetProperty("daily");
        var dates = daily.GetProperty("time");
        var days = new List<WeatherDay>();
        for (var i = 0; i < dates.GetArrayLength(); i++)
        {
            days.Add(new WeatherDay(
                DateOnly.ParseExact(dates[i].GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                daily.GetProperty("weather_code")[i].GetInt32(),
                daily.GetProperty("temperature_2m_max")[i].GetSingle(), daily.GetProperty("temperature_2m_min")[i].GetSingle()));
        }

        return new WeatherReport(
            city, current.GetProperty("temperature_2m").GetSingle(), current.GetProperty("weather_code").GetInt32(),
            current.GetProperty("is_day").GetInt32() == 1, days);
    }

    /// <summary>Описание по коду Всемирной метеорологической организации.</summary>
    public static (string Symbol, string Text) Describe(int code, bool isDay = true) => code switch
    {
        0 => (isDay ? "☀️" : "🌙", Tr("Ясно")),
        1 => (isDay ? "🌤️" : "🌙", Tr("Малооблачно")),
        2 => ("⛅", Tr("Переменная облачность")),
        3 => ("☁️", Tr("Пасмурно")),
        45 or 48 => ("🌫️", Tr("Туман")),
        >= 51 and <= 57 => ("🌦️", Tr("Морось")),
        >= 61 and <= 67 => ("🌧️", Tr("Дождь")),
        >= 71 and <= 77 or 85 or 86 => ("🌨️", Tr("Снег")),
        >= 80 and <= 82 => ("🌧️", Tr("Ливень")),
        >= 95 => ("⛈️", Tr("Гроза")),
        _ => ("🌡️", Tr("Нет данных")),
    };

    public static string Degrees(float value) => MathF.Round(value) switch
    {
        0f => "0°",
        > 0f and var warm => $"+{warm:0}°",
        var cold => $"−{-cold:0}°",
    };

    private static string Get(string address) => Client.GetStringAsync(new Uri(address)).GetAwaiter().GetResult();
}
