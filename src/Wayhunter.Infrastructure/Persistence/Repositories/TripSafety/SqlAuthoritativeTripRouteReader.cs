using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;

/// <summary>Reads only a route whose recorded trip version still matches the current plan.</summary>
public sealed class SqlAuthoritativeTripRouteReader(WayhunterSharedDbContext db) : IAuthoritativeTripHazardRouteReader
{
    public async Task<IReadOnlyList<RouteWaypoint>?> ReadAsync(Guid tripPlanId, CancellationToken cancellationToken)
    {
        if (tripPlanId == Guid.Empty || !db.Database.IsSqlServer()) return null;
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT r.GeometryJson FROM dbo.TripAuthoritativeRoutes r JOIN dbo.Trips t ON t.Id = r.TripId AND t.RowVersion = r.TripRowVersion WHERE r.TripId = @tripId";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@tripId";
            parameter.Value = tripPlanId;
            command.Parameters.Add(parameter);
            var value = await command.ExecuteScalarAsync(cancellationToken);
            if (value is not string json || json.Length > 2000000) return null;
            try
            {
                var points = JsonSerializer.Deserialize<RouteWaypoint[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                return points is { Length: >= 2 and <= 20000 } &&
                    points.All(p => p is not null && double.IsFinite(p.Latitude) && double.IsFinite(p.Longitude) &&
                        p.Latitude is >= -90 and <= 90 && p.Longitude is >= -180 and <= 180)
                    ? points : null;
            }
            catch (JsonException) { return null; }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
