using System;
using System.Collections.Generic;

namespace Wayhunter.Infrastructure.Integrations.Weather;

public sealed class WeatherProviderOptions
{
    public const string SectionName =
        "TravelPlanning:Weather";

    public bool Enabled { get; set; } = false;

    // Supported providers: OpenWeatherMap or OpenMeteo.
    // Preserve the existing default.
    public string Provider { get; set; } = "OpenWeatherMap";

    // Required only for OpenWeatherMap.
    public string? ApiKey { get; set; }

    public int CacheMaxAgeMinutes { get; set; } = 30;

    public int TimeoutSeconds { get; set; } = 15;

    public bool IsOpenMeteo =>
        string.Equals(
            Provider,
            "OpenMeteo",
            StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        var isOpenWeatherMap = string.Equals(
            Provider,
            "OpenWeatherMap",
            StringComparison.OrdinalIgnoreCase);

        if (!IsOpenMeteo && !isOpenWeatherMap)
        {
            errors.Add(
                "Weather provider must be OpenWeatherMap or OpenMeteo.");
        }

        if (Enabled &&
            isOpenWeatherMap &&
            string.IsNullOrWhiteSpace(ApiKey))
        {
            errors.Add(
                "Weather provider API key is required.");
        }

        if (CacheMaxAgeMinutes < 1 ||
            CacheMaxAgeMinutes > 1440)
        {
            errors.Add(
                "Weather cache maximum age must be " +
                "between 1 and 1440 minutes.");
        }

        if (TimeoutSeconds < 5 ||
            TimeoutSeconds > 60)
        {
            errors.Add(
                "Weather timeout must be " +
                "between 5 and 60 seconds.");
        }

        return errors;
    }

    public TimeSpan GetCacheMaximumAge()
    {
        if (CacheMaxAgeMinutes < 1 ||
            CacheMaxAgeMinutes > 1440)
        {
            throw new InvalidOperationException(
                "Invalid weather cache maximum age.");
        }

        return TimeSpan.FromMinutes(
            CacheMaxAgeMinutes);
    }
}
