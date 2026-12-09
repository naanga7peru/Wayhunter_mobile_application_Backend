using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;

namespace Wayhunter.Infrastructure.Integrations.Maps;

public sealed class MapboxPlacePickerProvider(
    HttpClient http,
    IOptions<MapsProviderOptions> options)
    : IPlacesProvider, IPlaceDetailsProvider
{
    private const string Endpoint =
        "https://api.mapbox.com/search/geocode/v6/forward";

    public Task<PlacesProviderResult> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
        => SearchCoreAsync(query, null, cancellationToken);

    public Task<PlacesProviderResult> GetDetailsAsync(
        string providerPlaceId,
        CancellationToken cancellationToken = default)
    {
        var temporary = providerPlaceId.StartsWith("mbt_", StringComparison.Ordinal);
        if (!temporary && !providerPlaceId.StartsWith("mb_", StringComparison.Ordinal))
            return Task.FromResult(Failure());

        try
        {
            var encoded = providerPlaceId[(temporary ? 4 : 3)..]
                .Replace('-', '+')
                .Replace('_', '/');

            encoded = encoded.PadRight(
                (encoded.Length + 3) / 4 * 4, '=');

            var mapboxId = System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(encoded));

            return SearchCoreAsync(mapboxId, providerPlaceId, cancellationToken, temporary);
        }
        catch (FormatException)
        {
            return Task.FromResult(Failure());
        }
    }

    private async Task<PlacesProviderResult> SearchCoreAsync(
        string query,
        string? expectedId,
        CancellationToken ct,
        bool? temporaryDetails = null)
    {
        ct.ThrowIfCancellationRequested();

        var settings = options.Value;

        var approved = string.Equals(
            Environment.GetEnvironmentVariable(
                "WAYHUNTER_MAPBOX_PERMANENT_APPROVED"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var temporaryDemo = string.Equals(
            Environment.GetEnvironmentVariable("WAYHUNTER_MAPBOX_TEMPORARY_DEMO"),
            "true", StringComparison.OrdinalIgnoreCase);
        var temporary = temporaryDetails ?? temporaryDemo;

        if ((!temporary && !approved) || (temporary && !temporaryDemo) ||
            !settings.EnableRoutes ||
            string.IsNullOrWhiteSpace(settings.RoutesServerApiKey) ||
            string.IsNullOrWhiteSpace(query) ||
            query.Length > 512)
            return Failure();

        var uri = Endpoint +
            "?q=" + Uri.EscapeDataString(query.Trim()) +
            "&country=lk" +
            "&language=en" +
            "&limit=10" +
            "&autocomplete=false" +
            (temporary ? "&permanent=false" : "&permanent=true") +
            "&access_token=" +
            Uri.EscapeDataString(settings.RoutesServerApiKey.Trim());

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(ct);

        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        try
        {
            using var request =
                new HttpRequestMessage(HttpMethod.Get, uri);

            using var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (!response.IsSuccessStatusCode)
                return Failure();

            await response.Content.LoadIntoBufferAsync(
                256 * 1024,
                timeout.Token);

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(timeout.Token));

            if (!document.RootElement.TryGetProperty(
                    "features", out var features) ||
                features.ValueKind != JsonValueKind.Array)
                return Failure();

            var results = new List<ExternalPlaceSuggestion>();

            foreach (var item in features.EnumerateArray())
            {
                var place = Parse(item, temporary);

                if (place == null)
                    continue;

                if (expectedId != null &&
                    place.ProviderPlaceId != expectedId)
                    continue;

                results.Add(place);
            }

            return new PlacesProviderResult(
                true,
                results
                    .DistinctBy(x => x.ProviderPlaceId)
                    .Take(10)
                    .ToArray(),
                null);
        }
        catch (OperationCanceledException)
            when (!ct.IsCancellationRequested)
        {
            return Failure();
        }
        catch (Exception ex)
            when (ex is HttpRequestException
                or JsonException
                or InvalidOperationException)
        {
            return Failure();
        }
    }

    private static ExternalPlaceSuggestion? Parse(
        JsonElement item, bool temporary)
    {
        if (!item.TryGetProperty("properties", out var p) ||
            !item.TryGetProperty("geometry", out var geometry) ||
            !geometry.TryGetProperty("coordinates", out var coordinates) ||
            coordinates.ValueKind != JsonValueKind.Array ||
            coordinates.GetArrayLength() < 2 ||
            !coordinates[0].TryGetDouble(out var lon) ||
            !coordinates[1].TryGetDouble(out var lat) ||
            !double.IsFinite(lat) ||
            !double.IsFinite(lon) ||
            lat is < -90 or > 90 ||
            lon is < -180 or > 180)
            return null;

        var mapboxId = ReadText(p, "mapbox_id");

        var name =
            ReadText(p, "full_address") ??
            ReadText(p, "name");

        if (string.IsNullOrWhiteSpace(mapboxId) ||
            string.IsNullOrWhiteSpace(name))
            return null;

        var id = (temporary ? "mbt_" : "mb_") + Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes(mapboxId))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        if (id.Length > 512)
            return null;

        return new ExternalPlaceSuggestion(
            id,
            name,
            lat,
            lon,
            "MapboxGeocoding");
    }

    private static string? ReadText(
        JsonElement item,
        string name)
        => item.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static PlacesProviderResult Failure()
        => new(false, [], "Mapbox geocoding unavailable.");
}

public sealed class MapboxUnavailableNearbyProvider
    : INearbyPlacesProvider
{
    public Task<PlacesProviderResult> SearchNearbyAsync(
        double latitude,
        double longitude,
        int radiusMeters,
        string searchTerm,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(
            new PlacesProviderResult(
                false,
                [],
                "Sri Lanka POI coverage is unavailable in Mapbox Search Box."));
    }
}
