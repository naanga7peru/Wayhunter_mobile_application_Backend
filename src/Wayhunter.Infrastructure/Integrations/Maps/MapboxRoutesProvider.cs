using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;

namespace Wayhunter.Infrastructure.Integrations.Maps;

/// <summary>
/// Calls Mapbox Directions from the server so the access token is never
/// returned to the mobile client or written to application logs.
/// </summary>
public sealed class MapboxRoutesProvider : IRoutesProvider
{
    private const string Endpoint =
        "https://api.mapbox.com/directions/v5/mapbox/driving/";
    private const int MaxCoordinates = 25;
    private const int MaxGeometryPoints = 20000;

    private readonly HttpClient _http;
    private readonly IOptions<MapsProviderOptions> _options;

    public MapboxRoutesProvider(
        HttpClient http,
        IOptions<MapsProviderOptions> options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public Task<RouteProviderResult> CalculateRouteAsync(
        IReadOnlyList<RouteWaypoint> orderedStops,
        CancellationToken cancellationToken = default)
        => CalculateCoreAsync(
            orderedStops,
            Array.Empty<RouteWaypoint>(),
            cancellationToken);

    public Task<RouteProviderResult> CalculateAvoidingAsync(
        IReadOnlyList<RouteWaypoint> orderedStops,
        IReadOnlyList<RouteWaypoint> excludedPoints,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (excludedPoints is null ||
            excludedPoints.Count < 1 ||
            excludedPoints.Count > 10 ||
            excludedPoints.Any(point =>
                point is null ||
                !Valid(point.Latitude, point.Longitude)))
        {
            return Task.FromResult(Failure());
        }

        return CalculateCoreAsync(
            orderedStops,
            excludedPoints,
            cancellationToken);
    }

    private async Task<RouteProviderResult> CalculateCoreAsync(
        IReadOnlyList<RouteWaypoint> orderedStops,
        IReadOnlyList<RouteWaypoint> excludedPoints,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orderedStops);
        cancellationToken.ThrowIfCancellationRequested();

        if (orderedStops.Count < 2 || orderedStops.Count > MaxCoordinates ||
            orderedStops.Any(stop => stop is null || !Valid(stop.Latitude, stop.Longitude)))
        {
            throw new ArgumentException(
                "Mapbox routes require 2 to 25 valid ordered coordinates.",
                nameof(orderedStops));
        }

        var settings = _options.Value;
        var token = settings.RoutesServerApiKey?.Trim();
        if (!settings.EnableRoutes || string.IsNullOrWhiteSpace(token))
            return Failure();

        var coordinates = string.Join(";", orderedStops.Select(stop =>
            string.Concat(
                stop.Longitude.ToString("R", CultureInfo.InvariantCulture),
                ",",
                stop.Latitude.ToString("R", CultureInfo.InvariantCulture))));
        var exclusion = excludedPoints.Count == 0
            ? string.Empty
            : "&exclude=" + Uri.EscapeDataString(
                string.Join(",", excludedPoints.Select(point =>
                    "point(" +
                    point.Longitude.ToString("R", CultureInfo.InvariantCulture) +
                    " " +
                    point.Latitude.ToString("R", CultureInfo.InvariantCulture) +
                    ")")));

        var uri = new Uri(
            Endpoint + coordinates +
            "?alternatives=false&overview=full&geometries=geojson" +
            exclusion +
            "&access_token=" +
            Uri.EscapeDataString(token));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode) return Failure();

            await response.Content.LoadIntoBufferAsync(512 * 1024, timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(
                timeout.Token);
            using var document = await JsonDocument.ParseAsync(
                stream,
                cancellationToken: timeout.Token);

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("code", out var code) ||
                code.GetString() != "Ok" ||
                !root.TryGetProperty("routes", out var routes) ||
                routes.ValueKind != JsonValueKind.Array ||
                routes.GetArrayLength() == 0)
            {
                return Failure();
            }

            var route = routes[0];
            if (!route.TryGetProperty("distance", out var distanceElement) ||
                !distanceElement.TryGetDouble(out var distanceMeters) ||
                !double.IsFinite(distanceMeters) || distanceMeters < 0 ||
                !route.TryGetProperty("duration", out var durationElement) ||
                !durationElement.TryGetDouble(out var durationSeconds) ||
                !double.IsFinite(durationSeconds) || durationSeconds < 0 ||
                !route.TryGetProperty("geometry", out var geometry) ||
                !geometry.TryGetProperty("coordinates", out var points) ||
                points.ValueKind != JsonValueKind.Array ||
                points.GetArrayLength() < 2 ||
                points.GetArrayLength() > MaxGeometryPoints)
            {
                return Failure();
            }

            var decoded = new List<RouteWaypoint>(points.GetArrayLength());
            foreach (var point in points.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Array ||
                    point.GetArrayLength() < 2 ||
                    !point[0].TryGetDouble(out var longitude) ||
                    !point[1].TryGetDouble(out var latitude) ||
                    !Valid(latitude, longitude))
                {
                    return Failure();
                }
                decoded.Add(new RouteWaypoint(latitude, longitude));
            }

            return new RouteProviderResult(
                true,
                decoded,
                distanceMeters / 1000.0,
                durationSeconds / 60.0,
                "MapboxDirections",
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failure();
        }
        catch (HttpRequestException)
        {
            return Failure();
        }
        catch (JsonException)
        {
            return Failure();
        }
        catch (InvalidOperationException)
        {
            return Failure();
        }
    }

    private static bool Valid(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude) &&
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

    private static RouteProviderResult Failure() => new(
        false,
        Array.Empty<RouteWaypoint>(),
        null,
        null,
        null,
        "Mapbox Directions provider unavailable.");
}
