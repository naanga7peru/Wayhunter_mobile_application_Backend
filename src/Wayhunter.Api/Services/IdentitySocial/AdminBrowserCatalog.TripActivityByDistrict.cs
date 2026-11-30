using Microsoft.EntityFrameworkCore;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private async Task<IResult> ReadTripActivityByDistrictAsync(
        HttpContext http, string actor, DateTimeOffset now, CancellationToken ct)
    {
        if (!await Active(actor, now).AnyAsync(grant => grant.Permission == TripDirectory &&
                grant.ResourceType == "trip" && grant.ResourceId != Guid.Empty, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (http.Request.Query.Count != 0)
            return Results.BadRequest();

        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "District trip analytics is unavailable.",
            extensions: new Dictionary<string, object?> { ["code"] = "DISTRICT_ANALYTICS_UNAVAILABLE" });
    }
}
