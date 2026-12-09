using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;
using Wayhunter.Infrastructure.Integrations.Maps;
using Xunit;

namespace Wayhunter.UnitTests.Modules.TravelPlanning;

public sealed class MapboxRoutesProviderTests
{
    private const string ValidResponse = """
    {
      "code":"Ok",
      "routes":[{
        "distance":1360,
        "duration":240,
        "geometry":{"type":"LineString","coordinates":[[80.025,9.661],[80.03,9.663],[80.0328,9.6658]]}
      }]
    }
    """;

    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Uri? RequestUri { get; private set; }
        public HttpMethod? Method { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = ValidResponse;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            RequestUri = request.RequestUri;
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static MapboxRoutesProvider Create(
        FakeHandler handler,
        bool enabled = true) => new(
            new HttpClient(handler),
            Options.Create(new MapsProviderOptions
            {
                EnableRoutes = enabled,
                RoutesProvider = "Mapbox",
                RoutesServerApiKey = "test-directions-token"
            }));

    [Fact]
    public async Task RouteResponse_ParsesGeometryDistanceDurationAndOrder()
    {
        var handler = new FakeHandler();
        var result = await Create(handler).CalculateRouteAsync(
        [
            new RouteWaypoint(9.6615, 80.0255),
            new RouteWaypoint(9.6658, 80.0328)
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal("MapboxDirections", result.ProviderName);
        Assert.Equal(1.36, result.DistanceKm!.Value, 5);
        Assert.Equal(4, result.EstimatedDurationMinutes!.Value, 5);
        Assert.Equal(3, result.RouteGeometry.Count);
        Assert.Equal(80.025, result.RouteGeometry[0].Longitude, 5);
        Assert.Equal(9.6658, result.RouteGeometry[^1].Latitude, 5);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Contains("80.0255,9.6615;80.0328,9.6658", handler.RequestUri!.AbsoluteUri);
        Assert.Contains("access_token=test-directions-token", handler.RequestUri.AbsoluteUri);
    }

    [Fact]
    public async Task DisabledProvider_DoesNotCallMapbox()
    {
        var handler = new FakeHandler();
        var result = await Create(handler, enabled: false).CalculateRouteAsync(
        [new RouteWaypoint(9.66, 80.02), new RouteWaypoint(9.67, 80.03)]);

        Assert.False(result.IsSuccess);
        Assert.Empty(result.RouteGeometry);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task MoreThanMapboxWaypointLimit_IsRejectedBeforeRequest()
    {
        var handler = new FakeHandler();
        var stops = Enumerable.Range(0, 26)
            .Select(index => new RouteWaypoint(9 + index / 1000d, 80 + index / 1000d))
            .ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Create(handler).CalculateRouteAsync(stops));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task InvalidResponse_FailsClosedWithoutGeometry()
    {
        var handler = new FakeHandler { Body = "{\"code\":\"NoRoute\",\"routes\":[]}" };
        var result = await Create(handler).CalculateRouteAsync(
        [new RouteWaypoint(9.66, 80.02), new RouteWaypoint(9.67, 80.03)]);

        Assert.False(result.IsSuccess);
        Assert.Empty(result.RouteGeometry);
        Assert.Null(result.DistanceKm);
        Assert.Null(result.EstimatedDurationMinutes);
    }
}
