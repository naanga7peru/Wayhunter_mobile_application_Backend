using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;

namespace Wayhunter.Infrastructure.Integrations.Weather;

public sealed class OpenMeteoProvider :
    IWeatherProvider,
    IWeatherForecastProvider
{
    private const string BaseUrl =
        "https://api.open-meteo.com/v1/forecast";

    private readonly HttpClient _httpClient;
    private readonly WeatherProviderOptions _options;

    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private DateTimeOffset _retryAtUtc = DateTimeOffset.MinValue;

    private async Task<HttpResponseMessage> GetWeatherResponseAsync(
        string url,
        CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);

        try
        {
            if (DateTimeOffset.UtcNow < _retryAtUtc)
            {
                return new HttpResponseMessage(
                    (System.Net.HttpStatusCode)429)
                {
                    ReasonPhrase = "Open-Meteo cooldown active"
                };
            }

            var response = await _httpClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if ((int)response.StatusCode == 429)
            {
                var now = DateTimeOffset.UtcNow;
                var retryAfter = response.Headers.RetryAfter;

                if (retryAfter?.Delta is { } delta &&
                    delta > TimeSpan.Zero)
                {
                    _retryAtUtc =
                        delta <= DateTimeOffset.MaxValue - now
                            ? now.Add(delta)
                            : DateTimeOffset.MaxValue;
                }
                else if (retryAfter?.Date is { } date && date > now)
                {
                    _retryAtUtc = date;
                }
                else
                {
                    _retryAtUtc = now.AddMinutes(5);
                }

                Console.WriteLine(
                    $"WEATHER_RATE_LIMIT RetryAfterUtc={_retryAtUtc:O}");
            }

            return response;
        }
        finally
        {
            _requestGate.Release();
        }
    }

    public OpenMeteoProvider(
        HttpClient httpClient,
        WeatherProviderOptions options)
    {
        _httpClient = httpClient
            ?? throw new ArgumentNullException(nameof(httpClient));

        _options = options
            ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<WeatherProviderResult> GetCurrentWeatherAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken = default)
    {
        ValidateCoordinates(latitude, longitude);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_options.Enabled ||
            !_options.IsOpenMeteo ||
            _options.Validate().Count > 0)
        {
            return Failure("Open-Meteo is not enabled.");
        }

        var coordinates = FormattableString.Invariant(
            $"latitude={latitude:R}&longitude={longitude:R}");

        var url = BaseUrl + "?" + coordinates +
            "&current=temperature_2m,relative_humidity_2m," +
            "apparent_temperature,is_day,precipitation,rain," +
            "weather_code,cloud_cover,wind_speed_10m," +
            "wind_direction_10m" +
            "&timezone=GMT&timeformat=unixtime" +
            "&temperature_unit=celsius" +
            "&wind_speed_unit=kmh" +
            "&precipitation_unit=mm";

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(
            TimeSpan.FromSeconds(_options.TimeoutSeconds));

        try
        {
            using var response = await GetWeatherResponseAsync(
                url, timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                return Failure(
                    $"Open-Meteo HTTP {(int)response.StatusCode}.");
            }

            await response.Content.LoadIntoBufferAsync(
                128 * 1024, timeout.Token);

            await using var stream =
                await response.Content.ReadAsStreamAsync(
                    timeout.Token);

            using var document =
                await JsonDocument.ParseAsync(
                    stream,
                    cancellationToken: timeout.Token);

            if (!document.RootElement.TryGetProperty(
                    "current", out var current) ||
                current.ValueKind != JsonValueKind.Object)
            {
                return Failure("Current weather is missing.");
            }

            var temperature = ReadNumber(
                current, "temperature_2m");

            if (temperature is null)
                return Failure("Invalid temperature.");

            if (!current.TryGetProperty(
                    "weather_code", out var codeElement) ||
                !codeElement.TryGetInt32(out var code) ||
                !IsKnownWeatherCode(code))
            {
                return Failure("Invalid weather code.");
            }

            if (!current.TryGetProperty(
                    "time", out var timeElement) ||
                !timeElement.TryGetInt64(out var timestamp) ||
                timestamp <= 0 ||
                timestamp > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                return Failure("Invalid weather observation time.");
            }

            var observedAt =
                DateTimeOffset.FromUnixTimeSeconds(timestamp);

            if (observedAt > DateTimeOffset.UtcNow)
                return Failure("Weather observation is from the future.");

            var daylight = ReadNumber(current, "is_day");

            var observation = new WeatherObservation(
                latitude,
                longitude,
                temperature.Value,
                GetCondition(code),
                observedAt,
                "OpenMeteo")
            {
                WeatherCode = code,

                HumidityPercent = ReadRange(
                    current, "relative_humidity_2m", 0, 100),

                FeelsLikeCelsius = ReadNumber(
                    current, "apparent_temperature"),

                IsDay = daylight switch
                {
                    1 => true,
                    0 => false,
                    _ => null
                },

                PrecipitationMillimeters = ReadNonNegative(
                    current, "precipitation"),

                RainMillimeters = ReadNonNegative(
                    current, "rain"),

                CloudCoverPercent = ReadRange(
                    current, "cloud_cover", 0, 100),

                WindSpeedKmh = ReadNonNegative(
                    current, "wind_speed_10m"),

                WindDirectionDegrees = ReadRange(
                    current, "wind_direction_10m", 0, 360)
            };

            return new WeatherProviderResult(
                true, observation, null);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failure("Open-Meteo request timed out.");
        }
        catch (HttpRequestException)
        {
            return Failure("Open-Meteo service unavailable.");
        }
        catch (Exception ex)
            when (ex is JsonException or InvalidOperationException)
        {
            return Failure("Invalid Open-Meteo response.");
        }
    }

    public async Task<IReadOnlyList<WeatherForecastPoint>?>
        GetForecastAsync(
            double latitude,
            double longitude,
            CancellationToken cancellationToken = default)
    {
        ValidateCoordinates(latitude, longitude);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_options.Enabled ||
            !_options.IsOpenMeteo ||
            _options.Validate().Count > 0)
        {
            return null;
        }

        var coordinates = FormattableString.Invariant(
            $"latitude={latitude:R}&longitude={longitude:R}");

        var url = BaseUrl + "?" + coordinates +
            "&hourly=temperature_2m,weather_code" +
            "&forecast_days=6" +
            "&timezone=GMT&timeformat=unixtime" +
            "&temperature_unit=celsius";

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(
            TimeSpan.FromSeconds(_options.TimeoutSeconds));

        try
        {
            using var response = await GetWeatherResponseAsync(
                url, timeout.Token);

            if (!response.IsSuccessStatusCode)
                return null;

            await response.Content.LoadIntoBufferAsync(
                128 * 1024, timeout.Token);

            await using var stream =
                await response.Content.ReadAsStreamAsync(
                    timeout.Token);

            using var document =
                await JsonDocument.ParseAsync(
                    stream,
                    cancellationToken: timeout.Token);

            var root = document.RootElement;

            if (!root.TryGetProperty("hourly", out var hourly))
                return null;

            var times = hourly.GetProperty("time");
            var temperatures = hourly.GetProperty("temperature_2m");
            var codes = hourly.GetProperty("weather_code");

            var count = times.GetArrayLength();

            if (count < 1 ||
                count > 200 ||
                temperatures.GetArrayLength() != count ||
                codes.GetArrayLength() != count)
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            var forecast = new List<WeatherForecastPoint>();

            for (var i = 0; i < count; i++)
            {
                if (!times[i].TryGetInt64(out var timestamp) ||
                    timestamp <= 0 ||
                    timestamp > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    continue;
                }

                var forecastAt =
                    DateTimeOffset.FromUnixTimeSeconds(timestamp);

                if (forecastAt <= now ||
                    forecastAt > now.AddDays(5))
                {
                    continue;
                }

                if (forecastAt.Hour % 3 != 0)
                    continue;

                if (temperatures[i].ValueKind != JsonValueKind.Number ||
                    !temperatures[i].TryGetDouble(out var temperature) ||
                    !double.IsFinite(temperature) ||
                    codes[i].ValueKind != JsonValueKind.Number ||
                    !codes[i].TryGetInt32(out var code) ||
                    !IsKnownWeatherCode(code))
                {
                    continue;
                }

                forecast.Add(new WeatherForecastPoint(
                    forecastAt,
                    temperature,
                    GetCondition(code)));

                if (forecast.Count >= 40)
                    break;
            }

            return forecast.Count > 0 ? forecast : null;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
            when (ex is HttpRequestException or
                        JsonException or
                        InvalidOperationException or
                        KeyNotFoundException or
                        IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static double? ReadNumber(
        JsonElement parent,
        string name)
    {
        if (parent.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetDouble(out var value) &&
            double.IsFinite(value))
        {
            return value;
        }

        return null;
    }

    private static double? ReadRange(
        JsonElement parent,
        string name,
        double minimum,
        double maximum)
    {
        var value = ReadNumber(parent, name);

        return value.HasValue &&
               value.Value >= minimum &&
               value.Value <= maximum
            ? value
            : null;
    }

    private static double? ReadNonNegative(
        JsonElement parent,
        string name)
    {
        var value = ReadNumber(parent, name);
        return value.HasValue && value.Value >= 0
            ? value
            : null;
    }

    private static bool IsKnownWeatherCode(int code) =>
        code is 0 or 1 or 2 or 3 or
        45 or 48 or
        51 or 53 or 55 or 56 or 57 or
        61 or 63 or 65 or 66 or 67 or
        71 or 73 or 75 or 77 or
        80 or 81 or 82 or 85 or 86 or
        95 or 96 or 99;

    private static string GetCondition(int code) =>
        code switch
        {
            0 => "Clear",
            1 => "Mainly clear",
            2 => "Partly cloudy",
            3 => "Overcast",

            45 or 48 => "Fog",

            51 => "Light drizzle",
            53 => "Moderate drizzle",
            55 => "Heavy drizzle",
            56 or 57 => "Freezing drizzle",

            61 => "Light rain",
            63 => "Moderate rain",
            65 => "Heavy rain",
            66 or 67 => "Freezing rain",

            71 or 73 or 75 or 77 => "Snow",

            80 => "Light rain showers",
            81 => "Moderate rain showers",
            82 => "Heavy rain showers",

            85 or 86 => "Snow showers",

            95 => "Thunderstorm",
            96 or 99 => "Thunderstorm with hail",

            _ => "Unknown"
        };

    private static WeatherProviderResult Failure(string reason) =>
        new(false, null, reason);

    private static void ValidateCoordinates(
        double latitude,
        double longitude)
    {
        if (!double.IsFinite(latitude) ||
            latitude < -90 ||
            latitude > 90)
        {
            throw new ArgumentOutOfRangeException(
                nameof(latitude));
        }

        if (!double.IsFinite(longitude) ||
            longitude < -180 ||
            longitude > 180)
        {
            throw new ArgumentOutOfRangeException(
                nameof(longitude));
        }
    }
}
