using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Domain.Modules.HunterPlaces.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.HunterPlaces;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Repositories.HunterPlaces;

/// <summary>
/// SQL implementation of the atomic M4 review boundary.
/// Uses existing EF mappings only; production registration and SQL
/// execution remain gated by the M4/DB readiness decisions.
/// </summary>
public sealed class SqlHunterReviewStore : IHunterReviewStore
{
    private readonly WayhunterSharedDbContext _db;

    public SqlHunterReviewStore(WayhunterSharedDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<HunterSubmissionResponseDto?> TryReviewPendingAsync(
        HunterReviewDecision decision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDecision(decision);

        var strategy = _db.Database.CreateExecutionStrategy();
        var attempt = 0;
        return await strategy.ExecuteAsync(async () =>
        {
            if (attempt++ > 0)
                _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

            var submission = await _db.HunterSubmissions
                .FromSqlInterpolated(
                    $"SELECT * FROM [Hunter_Submissions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {decision.HunterSubmissionId}")
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);

            if (submission is null ||
                submission.Status != HunterSubmissionStatus.PendingReview)
            {
                return null;
            }

            if (string.Equals(submission.UserId, decision.ReviewerUserId, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("A reporter cannot review their own submission.");
            if (!await new SqlHunterEvidenceStore(_db).HasCompleteVerifiedEvidenceAsync(
                    submission.Id, submission.UserId, cancellationToken))
                throw new InvalidOperationException("Verified live video evidence is required for review.");
            if (!await _db.Users.AsNoTracking().AnyAsync(x => x.UserId == decision.ReviewerUserId &&
                    x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, cancellationToken) ||
                !await _db.UserRoleAssignments.AsNoTracking().AnyAsync(x => x.UserId == decision.ReviewerUserId &&
                    x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, cancellationToken) ||
                !await _db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
                    x.UserId == decision.ReviewerUserId && x.Permission == "hunter.verification.write" &&
                    x.ResourceType == "hunterSubmission" && x.ResourceId == decision.HunterSubmissionId &&
                    x.GrantedAtUtc <= decision.ReviewedAtUtc && x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > decision.ReviewedAtUtc), cancellationToken))
                throw new UnauthorizedAccessException("Hunter review permission is unavailable.");

            if (!submission.SubmittedAtUtc.HasValue ||
                submission.SubmittedAtUtc.Value == default ||
                submission.SubmittedAtUtc.Value.Offset != TimeSpan.Zero ||
                decision.ReviewedAtUtc < submission.SubmittedAtUtc.Value)
            {
                throw new InvalidOperationException(
                    "Hunter submission timestamps are invalid for review.");
            }

            var updated = await _db.HunterSubmissions
                .Where(x => x.Id == decision.HunterSubmissionId &&
                            x.Status == HunterSubmissionStatus.PendingReview)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        x => x.Status,
                        decision.ResultingStatus),
                    cancellationToken);

            if (updated != 1)
                return null;

            _db.HunterReviewDecisions.Add(decision);

            await _db.HunterCaptureSessions
                .Where(x => x.HunterSubmissionId == decision.HunterSubmissionId &&
                            !x.IsConsumed && !x.IsRevoked)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.IsRevoked, true),
                    cancellationToken);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return ToResponse(submission, decision.ResultingStatus);
        });
    }

    private static void ValidateDecision(HunterReviewDecision? decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Id == Guid.Empty ||
            decision.HunterSubmissionId == Guid.Empty ||
            !Guid.TryParseExact(decision.ReviewerUserId, "D", out var reviewerId) ||
            reviewerId == Guid.Empty ||
            decision.ReviewedAtUtc == default ||
            decision.ReviewedAtUtc.Offset != TimeSpan.Zero ||
            decision.Reason?.Length > 2000 ||
            decision.ResultingStatus is not (HunterSubmissionStatus.Approved or HunterSubmissionStatus.Rejected) ||
            (decision.ResultingStatus == HunterSubmissionStatus.Rejected &&
             string.IsNullOrWhiteSpace(decision.Reason)))
        {
            throw new ArgumentException(
                "Hunter review decision is invalid.",
                nameof(decision));
        }
    }

    private static HunterSubmissionResponseDto ToResponse(
        HunterSubmission submission,
        HunterSubmissionStatus resultingStatus)
    {
        return new HunterSubmissionResponseDto
        {
            SubmissionId = submission.Id,
            PlaceName = submission.PlaceName,
            District = submission.District,
            Status = resultingStatus,
            CreatedAtUtc = submission.CreatedAtUtc,
            SubmittedAtUtc = submission.SubmittedAtUtc
        };
    }
}
