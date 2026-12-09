using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;

namespace Wayhunter.Infrastructure.Integrations.Maps;

// Limited local-demo use of the public Overpass service. Never persists POIs.
public sealed class OverpassNearbyPlacesProvider : INearbyPlacesProvider
{
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;
    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly MapsProviderOptions _options;

    public OverpassNearbyPlacesProvider(
        HttpClient http,
        IMemoryCache cache,
        IOptions<MapsProviderOptions> options)
    {
        _http = http;
        _cache = cache;
        _options = options.Value;
    }

    public async Task<PlacesProviderResult> SearchNearbyAsync(
        double latitude,
        double longitude,
        int radiusMeters,
        string searchTerm,
        CancellationToken cancellationToken = default)
    {
        if (!_options.EnableOverpassNearby ||
            !double.IsFinite(latitude) || latitude is < -90 or > 90 ||
            !double.IsFinite(longitude) || longitude is < -180 or > 180 ||
            radiusMeters != 1000 ||
            !Uri.TryCreate(_options.OverpassEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
            return Failure("unavailable");

        var filters = searchTerm switch
        {
            "restaurant" => new[] { "[\"amenity\"~\"^(restaurant|cafe|fast_food|food_court)$\"]" },
            "hospital" => new[] { "[\"amenity\"=\"hospital\"]", "[\"healthcare\"=\"hospital\"]" },
            "fuel station" => new[] { "[\"amenity\"=\"fuel\"]" },
            "police station" => new[] { "[\"amenity\"=\"police\"]" },
            "ATM" => new[] { "[\"amenity\"=\"atm\"]", "[\"atm\"=\"yes\"]" },
            "tourist attraction" => new[] {
                "[\"tourism\"~\"^(attraction|museum|viewpoint|gallery|zoo|theme_park)$\"]",
                "[\"historic\"]"
            },
            _ => null
        };
        if (filters is null) return Failure("unavailable");

        // Rounded cache cells reduce duplicate queries without storing user location.
        var key = $"overpass-nearby:{searchTerm}:{Math.Round(latitude, 4)}:{Math.Round(longitude, 4)}";
        if (_cache.TryGetValue(key, out PlacesProviderResult? cached) && cached is not null)
            return cached;

        await RequestGate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(key, out cached) && cached is not null)
                return cached;

            var wait = _lastRequestUtc.AddSeconds(1) - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
            _lastRequestUtc = DateTimeOffset.UtcNow;

            var center = string.Create(CultureInfo.InvariantCulture,
                $"{latitude:F6},{longitude:F6}");
            var query = "[out:json][timeout:12];(" +
                string.Concat(filters.Select(filter =>
                    $"nwr(around:1000,{center}){filter};")) +
                ");out center 200;";

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["data"] = query })
            };
            request.Headers.UserAgent.ParseAdd("WayhunterNearbyLocalDemo/1.0");
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return Failure("rate_limited");
            if (response.StatusCode is HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout)
                return Failure("timeout");
            if (!response.IsSuccessStatusCode)
                return Failure("unavailable");

            if (response.Content.Headers.ContentLength is > 1_000_000)
                return Failure("unavailable");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream,
                new JsonDocumentOptions { MaxDepth = 16 }, timeout.Token);
            if (!document.RootElement.TryGetProperty("elements", out var elements) ||
                elements.ValueKind != JsonValueKind.Array)
                return Failure("unavailable");

            var places = new List<ExternalPlaceSuggestion>();
            foreach (var element in elements.EnumerateArray())
            {
                if (!element.TryGetProperty("type", out var typeElement) ||
                    !element.TryGetProperty("id", out var idElement) ||
                    !element.TryGetProperty("tags", out var tags) ||
                    !idElement.TryGetInt64(out var id)) continue;

                var type = typeElement.GetString();
                if (type is not ("node" or "way" or "relation")) continue;
                var position = type == "node" ? element :
                    element.TryGetProperty("center", out var centerElement) ? centerElement : default;
                if (position.ValueKind != JsonValueKind.Object ||
                    !position.TryGetProperty("lat", out var latElement) ||
                    !position.TryGetProperty("lon", out var lonElement) ||
                    !latElement.TryGetDouble(out var lat) ||
                    !lonElement.TryGetDouble(out var lon)) continue;

                var name = Tag(tags, "name") ?? Tag(tags, "name:en");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var address = string.Join(", ", new[] {
                    Tag(tags, "addr:housenumber"), Tag(tags, "addr:street"),
                    Tag(tags, "addr:city"), Tag(tags, "addr:postcode")
                }.Where(value => !string.IsNullOrWhiteSpace(value)));
                places.Add(new ExternalPlaceSuggestion(
                    $"osm_{type}_{id}", name, lat, lon, "OpenStreetMap",
                    string.IsNullOrWhiteSpace(address) ? null : address));
            }

            var result = new PlacesProviderResult(true, places, null);
            _cache.Set(key, result, TimeSpan.FromSeconds(90));
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure("timeout");
        }
        catch (HttpRequestException)
        {
            return Failure("unavailable");
        }
        catch (JsonException)
        {
            return Failure("unavailable");
        }
        finally
        {
            RequestGate.Release();
        }
    }

    private static string? Tag(JsonElement tags, string key) =>
        tags.ValueKind == JsonValueKind.Object &&
        tags.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PlacesProviderResult Failure(string reason) =>
        new(false, Array.Empty<ExternalPlaceSuggestion>(), reason);
}
