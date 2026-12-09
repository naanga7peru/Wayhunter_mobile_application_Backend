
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

/// <summary>
/// SQL persistence for Hunter submission status changes.
///
/// Status update and capture-session revocation
/// must complete in one database transaction.
///
/// Production registration requires integration review.
/// </summary>
public sealed class SqlHunterSubmissionStatusTransitionStore
    : IHunterSubmissionStatusTransitionStore
{
    private readonly WayhunterSharedDbContext _db;
    private readonly IConfiguration? _configuration;

    public SqlHunterSubmissionStatusTransitionStore(
        WayhunterSharedDbContext db, IConfiguration? configuration = null)
    {
        _db = db ?? throw new ArgumentNullException(
            nameof(db));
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

        if (!IsAllowedTransition(
            expectedStatus,
            nextStatus))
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
                nameof(nextStatus));
        }

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();
            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            // Lock the submission row during the complete status and
            // capture-session revocation operation.
            var submission = await _db
                .Set<HunterSubmission>()
                .FromSqlInterpolated(
                    $"SELECT * FROM [Hunter_Submissions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {submissionId}")
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);

            if (submission is null || submission.Status != expectedStatus)
                return false;

            if (submittedAtUtc.HasValue && !await new SqlHunterEvidenceStore(_db)
                    .HasCompleteVerifiedEvidenceAsync(submissionId, submission.UserId, cancellationToken))
                throw new HunterEvidenceIncompleteException();

            var update = _db
                .Set<HunterSubmission>()
                .Where(x => x.Id == submissionId && x.Status == expectedStatus);

            var updated = submittedAtUtc.HasValue
                ? await update.ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Status, nextStatus)
                        .SetProperty(x => x.SubmittedAtUtc, submittedAtUtc.Value),
                    cancellationToken)
                : await update.ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.Status, nextStatus),
                    cancellationToken);

            if (updated != 1)
                return false;

            await _db
                .Set<HunterCaptureSessionRow>()
                .Where(x => x.HunterSubmissionId == submissionId &&
                            !x.IsConsumed && !x.IsRevoked)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.IsRevoked, true),
                    cancellationToken);

            if (submittedAtUtc.HasValue)
                await ProvisionLocalHunterReadAsync(submissionId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return true;
        });
    }

    private async Task ProvisionLocalHunterReadAsync(Guid submissionId, CancellationToken ct)
    {
        const string adminId = "7af22be5-7e49-4e1b-bf05-84a30878e361";
        if (_configuration?["AdminHunterReadProvisioning:Enabled"] != "true" ||
            _configuration["AdminHunterReadProvisioning:AuthorizedAdminUserId"] != adminId ||
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development" ||
            !_db.Database.IsSqlServer()) return;
        var connection = _db.Database.GetDbConnection();
        if (!string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            connection.Database != "Wayhunter_E2E_FlutterBackend") return;
        if (!await _db.Users.AnyAsync(x => x.UserId == adminId &&
                x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, ct) ||
            !await _db.UserRoleAssignments.AnyAsync(x => x.UserId == adminId &&
                x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, ct)) return;
        var grants = _db.Set<AdminBrowserReadGrant>();
        if (!await grants.AnyAsync(x => x.UserId == adminId && x.Permission == "hunter.verification.read" &&
                x.ResourceType == "hunterSubmission" && x.ResourceId == submissionId, ct))
            grants.Add(new AdminBrowserReadGrant { UserId = adminId, Permission = "hunter.verification.read",
                ResourceType = "hunterSubmission", ResourceId = submissionId, GrantedAtUtc = DateTimeOffset.UtcNow });

        if (_configuration["AdminHunterModerationProvisioning:Enabled"] == "true" &&
            _configuration["AdminHunterModerationProvisioning:AuthorizedAdminUserId"] == adminId &&
            !await grants.AnyAsync(x => x.UserId == adminId && x.Permission == "hunter.verification.write" &&
                x.ResourceType == "hunterSubmission" && x.ResourceId == submissionId, ct))
        {
            var submission = await _db.HunterSubmissions.AsNoTracking().SingleAsync(x => x.Id == submissionId, ct);
            if (submission.Status == HunterSubmissionStatus.PendingReview &&
                !string.Equals(submission.UserId, adminId, StringComparison.OrdinalIgnoreCase) &&
                await new SqlHunterEvidenceStore(_db).HasCompleteVerifiedEvidenceAsync(submissionId, submission.UserId, ct))
                grants.Add(new AdminBrowserReadGrant { UserId = adminId, Permission = "hunter.verification.write",
                    ResourceType = "hunterSubmission", ResourceId = submissionId, GrantedAtUtc = DateTimeOffset.UtcNow });
        }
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
