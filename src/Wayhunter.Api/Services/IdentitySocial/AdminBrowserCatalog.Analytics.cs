using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private async Task<IResult> ReadDashboardRegistrationsAsync(
        HttpContext http, IQueryable<Guid> allowed, DateTimeOffset now, CancellationToken ct)
    {
        if (!TryRegistrationDays(http.Request.Query["days"], out var days))
            return Results.BadRequest();

        var start = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1 - days), TimeSpan.Zero);
        var userIds = allowed.Select(id => id.ToString());
        var counts = await Db.Users.AsNoTracking()
            .Where(user => userIds.Contains(user.UserId) &&
                user.CreatedAtUtc >= start && user.CreatedAtUtc <= now)
            .GroupBy(user => EF.Functions.DateDiffDay(start, user.CreatedAtUtc))
            .Select(group => new { Day = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Day, row => row.Count, ct);

        return Results.Ok(CreateRegistrationSeries(start, days, counts));
    }

    internal static bool IsAllowedRegistrationDatabase(string? connectionString, string? instance)
    {
        const string authorizedInstance = "WayhunterADM01Private";
        if (!string.Equals(instance, authorizedInstance, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(connectionString))
            return false;

        try
        {
            var connection = new SqlConnectionStringBuilder(connectionString);
            return string.Equals(connection.DataSource, @"(localdb)\" + instance, StringComparison.OrdinalIgnoreCase) &&
                connection.InitialCatalog == "Wayhunter_Test_AdminBrowserCatalog_Admin7" &&
                connection.IntegratedSecurity &&
                connection.Keys.Cast<string>().Where(connection.ShouldSerialize).All(key => key is
                    "Data Source" or "Initial Catalog" or "Integrated Security" or "Encrypt" or
                    "Trust Server Certificate" or "Connect Timeout" or "Application Name" or
                    "Multiple Active Result Sets");
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static bool TryRegistrationDays(Microsoft.Extensions.Primitives.StringValues input, out int days)
    {
        days = input.Count == 1 ? input[0] switch { "7" => 7, "30" => 30, "90" => 90, _ => 0 } : 0;
        return days != 0;
    }

    internal static DashboardRegistrations CreateRegistrationSeries(
        DateTimeOffset start, int days, IReadOnlyDictionary<int, int> counts) =>
        new(Enumerable.Range(0, days).Select(day => new RegistrationBucket(
            DateOnly.FromDateTime(start.UtcDateTime.AddDays(day)), counts.GetValueOrDefault(day))).ToArray());

    internal sealed record RegistrationBucket(DateOnly DateUtc, int Count);
    internal sealed record DashboardRegistrations(RegistrationBucket[] Points);
}
