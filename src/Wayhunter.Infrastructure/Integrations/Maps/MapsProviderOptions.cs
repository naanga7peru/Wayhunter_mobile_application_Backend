
using System;
using System.Collections.Generic;

namespace Wayhunter.Infrastructure.Integrations.Maps;

/// <summary>
/// Server-side configuration for external Maps APIs.
/// Never expose these API keys to mobile clients.
/// </summary>
public sealed class MapsProviderOptions
{
    public const string SectionName = "TravelPlanning:Maps";

    public bool EnableGeocoding { get; set; }

    public bool EnablePlaces { get; set; }

    // Local demo only. Independent of paid Places/geocoding credentials.
    public bool EnableOverpassNearby { get; set; }

    public string OverpassEndpoint { get; set; } = "https://overpass-api.de/api/interpreter";

    public bool EnableRoutes { get; set; }

    // Supported values: Google or Mapbox. Google remains the default for
    // existing environments that already configure its Routes API key.
    public string RoutesProvider { get; set; } = "Google";

    // Load these from environment variables or
    // .NET User Secrets. Never commit real keys.
    public string? GeocodingServerApiKey { get; set; }

    public string? PlacesServerApiKey { get; set; }

    public string? RoutesServerApiKey { get; set; }

    /// <summary>
    /// Validates configuration without exposing secrets.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (EnableGeocoding &&
            string.IsNullOrWhiteSpace(
                GeocodingServerApiKey))
        {
            errors.Add(
                "Geocoding server API key is required.");
        }

        if (EnablePlaces &&
            string.IsNullOrWhiteSpace(
                PlacesServerApiKey))
        {
            errors.Add(
                "Places server API key is required.");
        }

        if (EnableRoutes &&
            string.IsNullOrWhiteSpace(
                RoutesServerApiKey))
        {
            errors.Add(
                "Routes server API key is required.");
        }

        if (!string.Equals(RoutesProvider, "Google", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(RoutesProvider, "Mapbox", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Routes provider must be Google or Mapbox.");
        }

        return errors;
    }
}
