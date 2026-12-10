using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Domain.Modules.HunterPlaces.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.HunterPlaces;

namespace Wayhunter.Infrastructure.Persistence.Repositories.HunterPlaces;

public sealed class SqlHunterSubmissionStatusTransitionStore
    : IHunterSubmissionStatusTransitionStore
{
    private readonly WayhunterSharedDbContext _db;
    private readonly IConfiguration? _configuration;

    public SqlHunterSubmissionStatusTransitionStore(
        WayhunterSharedDbContext db,
        IConfiguration? configuration = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _configuration = configuration;
    }

    public async Task<bool>
        TryTransitionAndRevokeCaptureSessionsAsync(
            Guid submissionId,
            HunterSubmissionStatus expectedStatus,
            HunterSubmissionStatus nextStatus,
            CancellationToken cancellationToken = default)
    {
        return await TransitionAndRevokeAsync(
            submissionId,
            expectedStatus,
            nextStatus,
            submittedAtUtc: null,
            cancellationToken);
    }

    public Task<bool> TrySubmitDraftAndRevokeCaptureSessionsAsync(
        Guid submissionId,
        DateTimeOffset submittedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (submittedAtUtc == default ||
            submittedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "A UTC submission time is required.",
                nameof(submittedAtUtc));
        }

        return TransitionAndRevokeAsync(
            submissionId,
            HunterSubmissionStatus.Draft,
            HunterSubmissionStatus.PendingReview,
            submittedAtUtc,
            cancellationToken);
    }

    private async Task<bool> TransitionAndRevokeAsync(
        Guid submissionId,
        HunterSubmissionStatus expectedStatus,
        HunterSubmissionStatus nextStatus,
        DateTimeOffset? submittedAtUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (submissionId == Guid.Empty)
        {
            throw new ArgumentException(
                "Hunter submission ID is required.",
                nameof(submissionId));
        }

        if (!IsAllowedTransition(expectedStatus, nextStatus))
        {
            throw new ArgumentException(
                "Unsupported Hunter status transition.",
                nameof(nextStatus));
        }

        if (expectedStatus == HunterSubmissionStatus.Draft &&
            nextStatus == HunterSubmissionStatus.PendingReview &&
            !submittedAtUtc.HasValue)
        {
            throw new ArgumentException(
                "Use the submission transition so SubmittedAtUtc is recorded.",
                nameof(submittedAtUtc));
        }

        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            // Lock the submission row during the transaction.
            var submission = await _db
                .Set<HunterSubmission>()
                .FromSqlInterpolated(
                    $"SELECT * FROM [Hunter_Submissions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {submissionId}")
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);

            if (submission is null ||
                submission.Status != expectedStatus)
            {
                return false;
            }

            // Preserve verified video evidence requirements.
            if (submittedAtUtc.HasValue &&
                !await new SqlHunterEvidenceStore(_db)
                    .HasCompleteVerifiedEvidenceAsync(
                        submissionId,
                        submission.UserId,
                        cancellationToken))
            {
                throw new HunterEvidenceIncompleteException();
            }

            var update = _db
                .Set<HunterSubmission>()
                .Where(x =>
                    x.Id == submissionId &&
                    x.Status == expectedStatus);

            var updated = submittedAtUtc.HasValue
                ? await update.ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, nextStatus)
                        .SetProperty(
                            x => x.SubmittedAtUtc,
                            submittedAtUtc.Value),
                    cancellationToken)
                : await update.ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, nextStatus),
                    cancellationToken);

            if (updated != 1)
                return false;

            // Revoke unused capture sessions.
            await _db
                .Set<HunterCaptureSessionRow>()
                .Where(x =>
                    x.HunterSubmissionId == submissionId &&
                    !x.IsConsumed &&
                    !x.IsRevoked)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.IsRevoked, true),
                    cancellationToken);

            if (submittedAtUtc.HasValue)
            {
                // Preserve existing local development provisioning.
                await ProvisionLocalHunterReadAsync(
                    submissionId,
                    cancellationToken);

                // Explicitly enabled hosted provisioning.
                await ProvisionProductionHunterReviewAsync(
                    submissionId,
                    cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);

            return true;
        });
    }

    // Existing local development provisioning.
    private async Task ProvisionLocalHunterReadAsync(
        Guid submissionId,
        CancellationToken ct)
    {
        const string adminId =
            "7af22be5-7e49-4e1b-bf05-84a30878e361";

        if (_configuration?[
                "AdminHunterReadProvisioning:Enabled"] != "true" ||
            _configuration[
                "AdminHunterReadProvisioning:AuthorizedAdminUserId"] != adminId ||
            Environment.GetEnvironmentVariable(
                "ASPNETCORE_ENVIRONMENT") != "Development" ||
            !_db.Database.IsSqlServer())
        {
            return;
        }

        var connection = _db.Database.GetDbConnection();

        if (!string.Equals(
                connection.DataSource,
                @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase) ||
            connection.Database != "Wayhunter_E2E_FlutterBackend")
        {
            return;
        }

        if (!await _db.Users.AnyAsync(x =>
                x.UserId == adminId &&
                x.Status == UserAccountStatus.Active &&
                x.DeletionRequestedAtUtc == null, ct) ||
            !await _db.UserRoleAssignments.AnyAsync(x =>
                x.UserId == adminId &&
                x.Role == "Admin" &&
                x.Status == "Active" &&
                x.RevokedAtUtc == null, ct))
        {
            return;
        }

        var grants = _db.Set<AdminBrowserReadGrant>();

        if (!await grants.AnyAsync(x =>
                x.UserId == adminId &&
                x.Permission == "hunter.verification.read" &&
                x.ResourceType == "hunterSubmission" &&
                x.ResourceId == submissionId, ct))
        {
            grants.Add(new AdminBrowserReadGrant
            {
                UserId = adminId,
                Permission = "hunter.verification.read",
                ResourceType = "hunterSubmission",
                ResourceId = submissionId,
                GrantedAtUtc = DateTimeOffset.UtcNow
            });
        }

        if (_configuration[
                "AdminHunterModerationProvisioning:Enabled"] == "true" &&
            _configuration[
                "AdminHunterModerationProvisioning:AuthorizedAdminUserId"] == adminId &&
            !await grants.AnyAsync(x =>
                x.UserId == adminId &&
                x.Permission == "hunter.verification.write" &&
                x.ResourceType == "hunterSubmission" &&
                x.ResourceId == submissionId, ct))
        {
            var submission = await _db.HunterSubmissions
                .AsNoTracking()
                .SingleAsync(x => x.Id == submissionId, ct);

            if (submission.Status ==
                    HunterSubmissionStatus.PendingReview &&
                !string.Equals(
                    submission.UserId,
                    adminId,
                    StringComparison.OrdinalIgnoreCase) &&
                await new SqlHunterEvidenceStore(_db)
                    .HasCompleteVerifiedEvidenceAsync(
                        submissionId,
                        submission.UserId,
                        ct))
            {
                grants.Add(new AdminBrowserReadGrant
                {
                    UserId = adminId,
                    Permission = "hunter.verification.write",
                    ResourceType = "hunterSubmission",
                    ResourceId = submissionId,
                    GrantedAtUtc = DateTimeOffset.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    // Read an explicit boolean configuration flag.
    private bool IsEnabled(string key)
    {
        return bool.TryParse(
            _configuration?[key],
            out var enabled) && enabled;
    }

    // Controlled production Hunter Admin provisioning.
    private async Task ProvisionProductionHunterReviewAsync(
        Guid submissionId,
        CancellationToken ct)
    {
        Console.WriteLine($"HUNTER_PROVISION configPresent={_configuration is not null}, enabled={IsEnabled("AdminHunterProductionProvisioning:Enabled")}, sql={_db.Database.IsSqlServer()}");
        if (_configuration is null ||
            !IsEnabled(
                "AdminHunterProductionProvisioning:Enabled") ||
            !_db.Database.IsSqlServer())
        {
            return;
        }

        Console.WriteLine("HUNTER_PROVISION configuration gate passed");
        // Production only.
        var environment =
            Environment.GetEnvironmentVariable(
                "DOTNET_ENVIRONMENT") ??
            Environment.GetEnvironmentVariable(
                "ASPNETCORE_ENVIRONMENT") ??
            "Production";

        if (!string.Equals(
                environment,
                "Production",
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Console.WriteLine("HUNTER_PROVISION environment gate passed");
        // Restrict provisioning to the configured hosted database.
        var expectedDb = _configuration[
            "AdminHunterProductionProvisioning:DatabaseName"];

        if (string.IsNullOrWhiteSpace(expectedDb) ||
            !string.Equals(
                _db.Database.GetDbConnection().Database,
                expectedDb,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Console.WriteLine("HUNTER_PROVISION database gate passed");
        // Only the explicitly authorized Admin account.
        var configuredAdminId = _configuration[
            "AdminHunterProductionProvisioning:AuthorizedAdminUserId"];

        if (!Guid.TryParseExact(
                configuredAdminId,
                "D",
                out var adminGuid) ||
            adminGuid == Guid.Empty)
        {
            return;
        }

        var adminId = adminGuid.ToString("D");

        Console.WriteLine("HUNTER_PROVISION admin ID format passed");
        // Verify active account.
        var activeAdmin = await _db.Users.AnyAsync(x =>
            x.UserId == adminId &&
            x.Status == UserAccountStatus.Active &&
            x.DeletionRequestedAtUtc == null,
            ct);

        Console.WriteLine($"HUNTER_PROVISION activeAdmin={activeAdmin}");
        if (!activeAdmin)
            return;

        // Verify existing Admin role.
        var activeAdminRole =
            await _db.UserRoleAssignments.AnyAsync(x =>
                x.UserId == adminId &&
                x.Role == "Admin" &&
                x.Status == "Active" &&
                x.RevokedAtUtc == null,
                ct);

        Console.WriteLine($"HUNTER_PROVISION activeAdminRole={activeAdminRole}");
        if (!activeAdminRole)
            return;

        var submission = await _db.HunterSubmissions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == submissionId,
                ct);

        if (submission is null ||
            submission.Status !=
                HunterSubmissionStatus.PendingReview)
        {
            return;
        }

        Console.WriteLine("HUNTER_PROVISION pending status passed");
        // Prevent self-review and self-approval provisioning.
        if (string.Equals(
                submission.UserId,
                adminId,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Console.WriteLine("HUNTER_PROVISION ownership gate passed");
        // Require complete verified evidence.
        var verifiedEvidence =
            await new SqlHunterEvidenceStore(_db)
                .HasCompleteVerifiedEvidenceAsync(
                    submissionId,
                    submission.UserId,
                    ct);

        Console.WriteLine($"HUNTER_PROVISION verifiedEvidence={verifiedEvidence}");
        if (!verifiedEvidence)
            return;

        var grants = _db.Set<AdminBrowserReadGrant>();
        var now = DateTimeOffset.UtcNow;

        // Look up any existing submission-specific read grant.
        var readGrant = await grants.SingleOrDefaultAsync(x =>
            x.UserId == adminId &&
            x.Permission == "hunter.verification.read" &&
            x.ResourceType == "hunterSubmission" &&
            x.ResourceId == submissionId,
            ct);

        if (readGrant is null)
        {
            grants.Add(new AdminBrowserReadGrant
            {
                UserId = adminId,
                Permission = "hunter.verification.read",
                ResourceType = "hunterSubmission",
                ResourceId = submissionId,
                GrantedAtUtc = now
            });
        }
        else if (readGrant.RevokedAtUtc != null ||
                 readGrant.GrantedAtUtc > now ||
                 (readGrant.ExpiresAtUtc.HasValue &&
                  readGrant.ExpiresAtUtc.Value <= now))
        {
            // Never reactivate a revoked or expired grant.
            return;
        }

        // Write permissions require separate explicit approval.
        var moderationEnabled =
            IsEnabled(
                "AdminHunterProductionProvisioning:EnableModerationWrites") &&
            IsEnabled(
                "AdminBrowserAuth:EnableHunterReviewWrites");

        if (moderationEnabled)
        {
            var writeGrantExists = await grants.AnyAsync(x =>
                x.UserId == adminId &&
                x.Permission == "hunter.verification.write" &&
                x.ResourceType == "hunterSubmission" &&
                x.ResourceId == submissionId,
                ct);

            if (!writeGrantExists)
            {
                grants.Add(new AdminBrowserReadGrant
                {
                    UserId = adminId,
                    Permission = "hunter.verification.write",
                    ResourceType = "hunterSubmission",
                    ResourceId = submissionId,
                    GrantedAtUtc = now
                });
            }
        }

        Console.WriteLine("HUNTER_PROVISION saving grants");
        await _db.SaveChangesAsync(ct);
    }

    private static bool IsAllowedTransition(
        HunterSubmissionStatus from,
        HunterSubmissionStatus to)
    {
        // Draft -> PendingReview
        if (from == HunterSubmissionStatus.Draft &&
            to == HunterSubmissionStatus.PendingReview)
        {
            return true;
        }

        // PendingReview -> Admin decision
        if (from == HunterSubmissionStatus.PendingReview &&
            to is (
                HunterSubmissionStatus.Held or
                HunterSubmissionStatus.Approved or
                HunterSubmissionStatus.Rejected))
        {
            return true;
        }

        return false;
    }
}
