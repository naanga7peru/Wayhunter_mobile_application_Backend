using Microsoft.EntityFrameworkCore;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private async Task<IResult> ReadDashboardRegistrationsAsync(
        HttpContext http, IQueryable<Guid> allowed, DateTimeOffset now, CancellationToken ct)
    {
        var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(Db.Database.GetConnectionString());
        if (!http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment() ||
            !string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            !connection.InitialCatalog.StartsWith("Wayhunter_Test_", StringComparison.Ordinal) ||
            !connection.IntegratedSecurity || !string.IsNullOrEmpty(connection.AttachDBFilename))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var input = http.Request.Query["days"];
        if (input.Count != 1 || input[0] is not ("7" or "30" or "90"))
            return Results.BadRequest();

        var days = int.Parse(input[0]!);
        var start = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1 - days), TimeSpan.Zero);
        var userIds = allowed.Select(id => id.ToString());
        var counts = await Db.Users.AsNoTracking()
            .Where(user => userIds.Contains(user.UserId) &&
                user.CreatedAtUtc >= start && user.CreatedAtUtc <= now)
            .GroupBy(user => EF.Functions.DateDiffDay(start, user.CreatedAtUtc))
            .Select(group => new { Day = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Day, row => row.Count, ct);

        var points = Enumerable.Range(0, days).Select(day => new RegistrationBucket(
            DateOnly.FromDateTime(start.UtcDateTime.AddDays(day)), counts.GetValueOrDefault(day))).ToArray();

        return Results.Ok(new DashboardRegistrations(points));
    }

    private sealed record RegistrationBucket(DateOnly DateUtc, int Count);
    private sealed record DashboardRegistrations(RegistrationBucket[] Points);
}
