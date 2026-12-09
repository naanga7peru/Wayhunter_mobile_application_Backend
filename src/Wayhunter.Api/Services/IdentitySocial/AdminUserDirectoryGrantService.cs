using Microsoft.EntityFrameworkCore;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Services.IdentitySocial;

internal static class AdminUserDirectoryGrantService
{
    private const string Permission = "users.directory.read";
    private const string ResourceType = "user";

    internal static async Task ProvisionAsync(
        WayhunterSharedDbContext db,
        IConfiguration configuration,
        IHostEnvironment environment,
        string verifiedUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment() ||
            !db.Database.IsSqlServer())
        {
            return;
        }

        var connection = db.Database.GetDbConnection();

        if (!string.Equals(
                connection.Database,
                "Wayhunter_E2E_FlutterBackend",
                StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(
                connection.DataSource,
                @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var adminId = configuration[
            "AdminUserDirectoryProvisioning:AuthorizedAdminUserId"];

        if (string.IsNullOrWhiteSpace(adminId) ||
            !Guid.TryParse(adminId, out _) ||
            !Guid.TryParse(verifiedUserId, out var resourceId) ||
            resourceId == Guid.Empty)
        {
            return;
        }

        var adminActive = await db.Users.AnyAsync(
            x => x.UserId == adminId &&
                 x.Status == UserAccountStatus.Active &&
                 x.DeletionRequestedAtUtc == null,
            cancellationToken);

        if (!adminActive)
        {
            return;
        }

        var roleActive = await db.UserRoleAssignments.AnyAsync(
            x => x.UserId == adminId &&
                 x.Role == "Admin" &&
                 x.Status == "Active" &&
                 x.RevokedAtUtc == null,
            cancellationToken);

        if (!roleActive)
        {
            return;
        }

        var grants = db.Set<AdminBrowserReadGrant>();

        var existing = await grants.AnyAsync(
            x => x.UserId == adminId &&
                 x.Permission == Permission &&
                 x.ResourceType == ResourceType &&
                 x.ResourceId == resourceId,
            cancellationToken);

        if (existing)
        {
            return;
        }

        grants.Add(new AdminBrowserReadGrant
        {
            UserId = adminId,
            Permission = Permission,
            ResourceType = ResourceType,
            ResourceId = resourceId,
            GrantedAtUtc = now,
            ExpiresAtUtc = null,
            RevokedAtUtc = null
        });
    }
}