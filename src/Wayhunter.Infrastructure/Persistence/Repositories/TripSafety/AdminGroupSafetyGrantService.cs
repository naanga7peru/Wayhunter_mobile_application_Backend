using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;

internal static class AdminGroupSafetyGrantService
{
    private const string AdminId = "7af22be5-7e49-4e1b-bf05-84a30878e361";
    private const string Permission = "group-trips.safety.read";

    internal static async Task ProvisionAsync(
        WayhunterSharedDbContext db, IConfiguration? configuration,
        Guid tripId, Guid sessionId, CancellationToken ct)
    {
        if (configuration is null || tripId == Guid.Empty || sessionId == Guid.Empty ||
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development" ||
            !db.Database.IsSqlServer() ||
            !string.Equals(configuration["AdminBrowserAuth:EnableAuditedGroupSafetyReads"],
                "true", StringComparison.OrdinalIgnoreCase) ||
            configuration["AdminGroupSafetyProvisioning:AuthorizedAdminUserId"] != AdminId)
            return;

        var connection = db.Database.GetDbConnection();
        if (connection.Database != "Wayhunter_E2E_FlutterBackend" ||
            !string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase)) return;

        if (!await db.Users.AnyAsync(x => x.UserId == AdminId &&
                x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, ct) ||
            !await db.UserRoleAssignments.AnyAsync(x => x.UserId == AdminId &&
                x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, ct)) return;

        var eligible = await (
            from member in db.TripMembers
            join invitation in db.TripInvitations on member.InvitationId equals invitation.Id
            where member.TripPlanId == tripId && member.IsActive &&
                  invitation.TripPlanId == tripId &&
                  invitation.RecipientUserId == member.MemberUserId &&
                  invitation.Status == TripInvitationStatus.Accepted
            select member.Id).AnyAsync(ct);
        if (!eligible) return;

        var grants = db.Set<AdminBrowserReadGrant>();
        var tripGrant = await grants.SingleOrDefaultAsync(x => x.UserId == AdminId &&
            x.Permission == Permission && x.ResourceType == "trip" && x.ResourceId == tripId, ct);
        if (tripGrant is { RevokedAtUtc: not null } ||
            tripGrant?.ExpiresAtUtc is { } expiry && expiry <= DateTimeOffset.UtcNow)
            return;

        var sessionGrant = await grants.SingleOrDefaultAsync(x => x.UserId == AdminId &&
            x.Permission == Permission && x.ResourceType == "tripSession" && x.ResourceId == sessionId, ct);
        if (sessionGrant is { RevokedAtUtc: not null } ||
            sessionGrant?.ExpiresAtUtc is { } sessionExpiry && sessionExpiry <= DateTimeOffset.UtcNow)
            return;

        var now = DateTimeOffset.UtcNow;
        if (tripGrant is null)
            grants.Add(new AdminBrowserReadGrant
            {
                UserId = AdminId, Permission = Permission, ResourceType = "trip",
                ResourceId = tripId, GrantedAtUtc = now
            });
        if (sessionGrant is null)
            grants.Add(new AdminBrowserReadGrant
            {
                UserId = AdminId, Permission = Permission, ResourceType = "tripSession",
                ResourceId = sessionId, GrantedAtUtc = now
            });
    }
}
