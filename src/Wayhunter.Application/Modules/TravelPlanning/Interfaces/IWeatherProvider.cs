using System;
using System.Threading;
using System.Threading.Tasks;

namespace Wayhunter.Application.Modules.TravelPlanning.Interfaces;

// Provider-neutral weather contract.
public interface IWeatherProvider
{
    Task<WeatherProviderResult> GetCurrentWeatherAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken = default);
}

// Actual weather data returned by a provider.
public sealed record WeatherObservation(
    double Latitude,
    double Longitude,
    double TemperatureCelsius,
    string Condition,
    DateTimeOffset ObservedAtUtc,
    string ProviderName
)
{
    // Optional details for Mapbox 2D weather visualization.
    public int? WeatherCode { get; init; }

    public double? HumidityPercent { get; init; }

    public double? FeelsLikeCelsius { get; init; }

    public bool? IsDay { get; init; }

    public double? PrecipitationMillimeters { get; init; }

    public double? RainMillimeters { get; init; }

    public double? CloudCoverPercent { get; init; }

    public double? WindSpeedKmh { get; init; }

    public double? WindDirectionDegrees { get; init; }
}

// Explicit success or failure response.
public sealed record WeatherProviderResult(
    bool IsSuccess,
    WeatherObservation? Observation,
    string? FailureReason
);
