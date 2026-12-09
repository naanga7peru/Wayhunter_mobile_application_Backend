using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Domain.Modules.TripSafety.Enums;

namespace Wayhunter.Api.Controllers.Mobile.TripSafety;

[ApiController]
[Authorize]
[Route("api/mobile/hazards/nearby")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NearbyHazardsController(IHazardReportRepository hazards, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] double latitude, [FromQuery] double longitude,
        CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out _)) return Unauthorized();
        if (!double.IsFinite(latitude) || latitude is < -90 or > 90 ||
            !double.IsFinite(longitude) || longitude is < -180 or > 180) return BadRequest();
        var now = clock.GetUtcNow().ToUniversalTime();
        var candidates = await hazards.GetActiveAtAsync(now, ct);
        var nearby = candidates.Where(h => h.Status == HazardStatus.Verified && h.IsWarningActive(now) &&
                h.Latitude.HasValue && h.Longitude.HasValue &&
                !(h.Description?.Contains("LOCAL DEMO TEST ONLY", StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(h => new { Hazard = h, Distance = DistanceMeters(latitude, longitude, h.Latitude!.Value, h.Longitude!.Value) })
            .Where(x => x.Distance <= 1000)
            .OrderBy(x => x.Distance).ThenBy(x => x.Hazard.Id).Take(50)
            .Select(x => new { hazardId = x.Hazard.Id, description = x.Hazard.Description,
                latitude = x.Hazard.Latitude, longitude = x.Hazard.Longitude,
                photoCapturedAtUtc = x.Hazard.PhotoCapturedAtUtc, distanceMeters = Math.Round(x.Distance) })
            .ToArray();
        return Ok(nearby);
    }

    private static double DistanceMeters(double a, double b, double c, double d)
    {
        const double radius = 6371000;
        var lat = (c - a) * Math.PI / 180 / 2;
        var lon = (d - b) * Math.PI / 180 / 2;
        var h = Math.Pow(Math.Sin(lat), 2) + Math.Cos(a * Math.PI / 180) *
            Math.Cos(c * Math.PI / 180) * Math.Pow(Math.Sin(lon), 2);
        return 2 * radius * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }
}
