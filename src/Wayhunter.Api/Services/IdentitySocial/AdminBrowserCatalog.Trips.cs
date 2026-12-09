using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wayhunter.Api.Authorization;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private const string TripDirectory = "trips.directory.read";
    private const string GroupSafety = "group-trips.safety.read";

    private async Task<IResult?> ReadAuditedTripsAsync(
        HttpContext http, AdminBrowserRead operation, string actor, CancellationToken ct)
    {
        if (operation is not (AdminBrowserRead.Trips or AdminBrowserRead.SafetySessions or AdminBrowserRead.SafetySession))
            return null;

        if (!configuration.GetValue<bool>("AdminBrowserAuth:EnableAuditedTripReads"))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (operation != AdminBrowserRead.Trips &&
            !configuration.GetValue<bool>("AdminBrowserAuth:EnableAuditedGroupSafetyReads"))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!Guid.TryParseExact(actor, "D", out var actorId) || actorId == Guid.Empty)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!TryPageValue(http, "page", 1, out var page) || !TryPageValue(http, "pageSize", 20, out var size) ||
            page < 1 || size is < 1 or > 100 || (page - 1L) * size > int.MaxValue)
            return Results.BadRequest();

        Guid? trip = null;
        Guid? session = null;
        if (operation == AdminBrowserRead.SafetySession)
        {
            trip = RouteId(http, "tripPlanId");
            session = RouteId(http, "sessionId");
            if (trip == Guid.Empty || session == Guid.Empty)
                return Results.BadRequest();
            page = 1;
            size = 1;
        }
        else if (operation == AdminBrowserRead.Trips && http.Request.Query.TryGetValue("tripId", out var input))
        {
            if (input.Count != 1 || !Guid.TryParseExact(input[0], "D", out var id) || id == Guid.Empty)
                return Results.BadRequest();
            trip = id;
        }
        string? statusFilter = null;
        if (operation == AdminBrowserRead.Trips && http.Request.Query.TryGetValue("status", out var statusInput))
        {
            if (statusInput.Count != 1 || statusInput[0] is not ("active" or "completed"))
                return Results.BadRequest();
            statusFilter = statusInput[0];
        }

        // Use the same serializable transaction as cookie, session and role validation.
        // The middleware commits successfully before executing the buffered result.
        await using var command = Db.Database.GetDbConnection().CreateCommand();
        command.Transaction = Db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = operation == AdminBrowserRead.Trips
            ? "dbo.ReadScopedAdminTrips" : "dbo.ReadScopedAdminSafetySessions";
        command.Parameters.Add(new SqlParameter("@Actor", SqlDbType.UniqueIdentifier) { Value = actorId });
        command.Parameters.Add(new SqlParameter("@TripId", SqlDbType.UniqueIdentifier) { Value = (object?)trip ?? DBNull.Value });
        if (operation != AdminBrowserRead.Trips)
            command.Parameters.Add(new SqlParameter("@SessionId", SqlDbType.UniqueIdentifier) { Value = (object?)session ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@Page", SqlDbType.Int) { Value = page });
        command.Parameters.Add(new SqlParameter("@PageSize", SqlDbType.Int) { Value = size });
        if (operation == AdminBrowserRead.Trips)
            command.Parameters.Add(new SqlParameter("@StatusFilter", SqlDbType.VarChar, 16)
                { Value = (object?)statusFilter ?? DBNull.Value });

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var status = reader.GetInt32(0);
        if (status is 403 or 404)
            return Results.StatusCode(status);
        if (status != 200)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var totalCount = reader.GetInt32(1);
        var hasNext = reader.GetBoolean(2);
        if (!await reader.NextResultAsync(ct))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (operation == AdminBrowserRead.Trips)
        {
            var items = new List<ScopedTrip>();
            while (await reader.ReadAsync(ct))
                items.Add(new(reader.GetGuid(0), reader.GetInt32(1), DateOnly.FromDateTime(reader.GetDateTime(2)),
                    DateOnly.FromDateTime(reader.GetDateTime(3)), reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5)));
            return Results.Ok(new { items, totalCount, hasNext });
        }

        if (operation == AdminBrowserRead.SafetySession)
        {
            if (!await reader.ReadAsync(ct))
                return Results.NotFound();
            var item = SessionRow(reader);
            return Results.Ok(new
            {
                Target = new { item.TripPlanId, item.SessionId },
                item.TripStatus, item.SessionStatus, item.StartedAtUtc, item.FinishedAtUtc, item.ActiveParticipantCount,
                Hazards = (object?)null, ActiveSeparationCount = (int?)null, CheckedInParticipantCount = (int?)null
            });
        }

        var sessions = new List<ScopedSession>();
        while (await reader.ReadAsync(ct))
            sessions.Add(SessionRow(reader));
        return Results.Ok(new { Items = sessions, totalCount, hasNext });
    }

    private static ScopedSession SessionRow(DbDataReader reader) =>
        new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.GetFieldValue<DateTimeOffset>(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            reader.GetInt32(6));

    private sealed record ScopedTrip(Guid TripId, int DraftStatus, DateOnly StartDate, DateOnly EndDate,
        int PlannedStopCount, int? SessionStatus);
    private sealed record ScopedSession(Guid TripPlanId, Guid SessionId, int TripStatus, int SessionStatus,
        DateTimeOffset StartedAtUtc, DateTimeOffset? FinishedAtUtc, int ActiveParticipantCount);
}

