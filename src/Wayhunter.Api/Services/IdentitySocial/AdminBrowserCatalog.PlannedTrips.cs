using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private async Task<IResult> ReadPlannedTripCountsAsync(HttpContext http, string actor, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("AdminBrowserAuth:EnableAuditedTripReads"))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!Guid.TryParseExact(actor, "D", out var actorId) || actorId == Guid.Empty)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var query = http.Request.Query;
        var window = query["window"];
        if (query.Count != 2 || !TryRegistrationDays(query["days"], out var days) ||
            window.Count != 1 || window[0] is not ("previous" or "upcoming"))
            return Results.BadRequest();

        await using var command = Db.Database.GetDbConnection().CreateCommand();
        command.Transaction = Db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "dbo.ReadScopedAdminPlannedTripCounts";
        command.Parameters.Add(new SqlParameter("@Actor", SqlDbType.UniqueIdentifier) { Value = actorId });
        command.Parameters.Add(new SqlParameter("@Days", SqlDbType.Int) { Value = days });
        command.Parameters.Add(new SqlParameter("@Upcoming", SqlDbType.Bit) { Value = window[0] == "upcoming" });

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException("Missing audited planned trips result.");
        if (reader.GetInt32(0) == StatusCodes.Status403Forbidden)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (reader.GetInt32(0) != StatusCodes.Status200OK)
            throw new InvalidOperationException("Unexpected audited planned trips status.");

        var start = DateOnly.FromDateTime(reader.GetDateTime(1));
        if (!await reader.NextResultAsync(ct))
            throw new InvalidOperationException("Missing audited planned trip counts.");

        var counts = new Dictionary<DateOnly, long>();
        while (await reader.ReadAsync(ct))
            counts.Add(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetInt64(1));

        var points = Enumerable.Range(0, days).Select(offset =>
        {
            var date = start.AddDays(offset);
            return new PlannedTripBucket(date, counts.GetValueOrDefault(date));
        }).ToArray();
        return Results.Ok(new PlannedTripCounts(points));
    }

    private sealed record PlannedTripBucket(DateOnly DateUtc, long Count);
    private sealed record PlannedTripCounts(PlannedTripBucket[] Points);
}
