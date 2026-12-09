using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;

internal static class AdminHazardReadGrantService
{
    private const string AdminId = "7af22be5-7e49-4e1b-bf05-84a30878e361";

    internal static async Task ProvisionVerifiedModerationAsync(WayhunterSharedDbContext db,
        IConfiguration? configuration, HazardReport hazard, CancellationToken ct)
    {
        if (configuration is null || !bool.TryParse(configuration["AdminHazardModerationProvisioning:Enabled"], out var enabled) || !enabled ||
            configuration["AdminHazardReadProvisioning:AuthorizedAdminUserId"] != AdminId ||
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development" || !db.Database.IsSqlServer() ||
            db.Database.GetDbConnection().Database != "Wayhunter_E2E_FlutterBackend" ||
            !string.Equals(db.Database.GetDbConnection().DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(hazard.ReporterUserId, AdminId, StringComparison.OrdinalIgnoreCase) ||
            hazard.Status != HazardStatus.Reported || !hazard.Latitude.HasValue || !hazard.Longitude.HasValue ||
            string.IsNullOrWhiteSpace(hazard.PhotoAssetReference)) return;
        if (!await db.Users.AnyAsync(x => x.UserId == AdminId && x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, ct) ||
            !await db.UserRoleAssignments.AnyAsync(x => x.UserId == AdminId && x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, ct)) return;
        var grants = db.Set<AdminBrowserReadGrant>();
        if (await grants.AnyAsync(x => x.UserId == AdminId && x.Permission == "hazards.moderation.write" &&
            x.ResourceType == "hazard" && x.ResourceId == hazard.Id, ct)) return;
        grants.Add(new AdminBrowserReadGrant { UserId = AdminId, Permission = "hazards.moderation.write",
            ResourceType = "hazard", ResourceId = hazard.Id, GrantedAtUtc = DateTimeOffset.UtcNow });
    }

    internal static async Task ProvisionAsync(WayhunterSharedDbContext db,
        IConfiguration? configuration, HazardReport hazard, CancellationToken ct)
    {
        if (configuration is null ||
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development" ||
            !db.Database.IsSqlServer() ||
            configuration["AdminHazardReadProvisioning:AuthorizedAdminUserId"] != AdminId ||
            hazard.Status != HazardStatus.Reported ||
            !hazard.Latitude.HasValue || !hazard.Longitude.HasValue ||
            string.IsNullOrWhiteSpace(hazard.PhotoAssetReference)) return;

        var connection = db.Database.GetDbConnection();
        if (connection.Database != "Wayhunter_E2E_FlutterBackend" ||
            !string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase)) return;

        if (!await db.Users.AnyAsync(x => x.UserId == AdminId &&
                x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, ct) ||
            !await db.UserRoleAssignments.AnyAsync(x => x.UserId == AdminId &&
                x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, ct)) return;

        var grants = db.Set<AdminBrowserReadGrant>();
        if (await grants.AnyAsync(x => x.UserId == AdminId &&
                x.Permission == "hazards.read" && x.ResourceType == "hazard" &&
                x.ResourceId == hazard.Id, ct)) return;

        grants.Add(new AdminBrowserReadGrant
        {
            UserId = AdminId,
            Permission = "hazards.read",
            ResourceType = "hazard",
            ResourceId = hazard.Id,
            GrantedAtUtc = DateTimeOffset.UtcNow
        });
    }
}
