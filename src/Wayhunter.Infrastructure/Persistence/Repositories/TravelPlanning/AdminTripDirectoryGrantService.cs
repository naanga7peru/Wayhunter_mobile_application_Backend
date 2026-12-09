using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Repositories.TravelPlanning;

internal static class AdminTripDirectoryGrantService
{
    internal static async Task ProvisionAsync(
        WayhunterSharedDbContext db,
        IConfiguration configuration,
        Guid tripId,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
                "Development", StringComparison.Ordinal) || !db.Database.IsSqlServer() ||
            !string.Equals(configuration["AdminBrowserAuth:EnableAuditedTripReads"],
                "true", StringComparison.OrdinalIgnoreCase) ||
            tripId == Guid.Empty) return;

        var connection = db.Database.GetDbConnection();
        if (connection.Database != "Wayhunter_E2E_FlutterBackend" ||
            !string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase)) return;

        var adminId = configuration["AdminTripDirectoryProvisioning:AuthorizedAdminUserId"];
        if (adminId != "7af22be5-7e49-4e1b-bf05-84a30878e361") return;

        if (!await db.Users.AnyAsync(x => x.UserId == adminId &&
                x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null,
                cancellationToken) ||
            !await db.UserRoleAssignments.AnyAsync(x => x.UserId == adminId &&
                x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null,
                cancellationToken)) return;

        var grants = db.Set<AdminBrowserReadGrant>();
        if (await grants.AnyAsync(x => x.UserId == adminId &&
                x.Permission == "trips.directory.read" && x.ResourceType == "trip" &&
                x.ResourceId == tripId, cancellationToken)) return;

        grants.Add(new AdminBrowserReadGrant
        {
            UserId = adminId,
            Permission = "trips.directory.read",
            ResourceType = "trip",
            ResourceId = tripId,
            GrantedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = null,
            RevokedAtUtc = null
        });
    }
}
