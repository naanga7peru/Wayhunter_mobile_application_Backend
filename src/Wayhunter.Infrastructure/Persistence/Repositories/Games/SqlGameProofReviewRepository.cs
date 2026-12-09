
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Domain.Modules.Games.Services;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

/// <summary>
/// M5 SQL proof review and progress persistence.
///
/// Supports stage-proof approval and rejection. Approval of
/// the final stage creates a pending SQL completion for the
/// separate Admin winner review workflow.
///
/// Uses existing schema. No migrations or production DI.
/// </summary>
public sealed class SqlGameProofReviewRepository
    : IGameStageProofDecisionStore
{
    private readonly WayhunterSharedDbContext _db;
    private readonly IGameStageProofDecisionAuthorizer _authorizer;

    public SqlGameProofReviewRepository(
        WayhunterSharedDbContext db,
        IGameStageProofDecisionAuthorizer authorizer)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _authorizer = authorizer ??
            throw new ArgumentNullException(nameof(authorizer));
    }

    public async Task<GameStageProofDecisionResultDto> ApplyDecisionAsync(
        GameStageProofDecisionCommand command,
        string authenticatedReviewerUserId,
        DateTimeOffset reviewedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.DecisionId == Guid.Empty ||
            command.GameId == Guid.Empty ||
            command.AttemptId == Guid.Empty ||
            command.EvidenceId == Guid.Empty ||
            command.StepNumber <= 0)
        {
            throw new ArgumentException(
                "Invalid Game proof decision identifiers.",
                nameof(command));
        }

        if (string.IsNullOrWhiteSpace(authenticatedReviewerUserId))
        {
            throw new ArgumentException(
                "Authenticated reviewer is required.",
                nameof(authenticatedReviewerUserId));
        }

        if (reviewedAtUtc == default ||
            reviewedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "Valid server UTC time is required.",
                nameof(reviewedAtUtc));
        }

        string reviewerId = authenticatedReviewerUserId.Trim();

        string? reason = string.IsNullOrWhiteSpace(command.Reason)
            ? null
            : command.Reason.Trim();

        if (!command.Approved && reason is null)
        {
            throw new ArgumentException(
                "Rejection reason is required.",
                nameof(command));
        }

        if (reason is { Length: > 1000 })
        {
            throw new ArgumentException(
                "Review reason exceeds 1000 characters.",
                nameof(command));
        }

        if (!_db.Database.IsSqlServer())
        {
            throw new InvalidOperationException(
                "Game proof review persistence requires SQL Server.");
        }

        // Authorization must never depend on a client-side flag.
        bool authorized = await _authorizer.IsAuthorizedAsync(
            reviewerId,
            command.GameId,
            cancellationToken);

        if (!authorized)
        {
            throw new UnauthorizedAccessException(
                "Reviewer is not authorized for this Game.");
        }

        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    cancellationToken);

            // Serialize review decisions for this Game.
            var lockedGame = await _db.Games
                .FromSqlInterpolated(
                    $"SELECT * FROM [dbo].[Games] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {command.GameId}")
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);

            if (lockedGame is null)
            {
                throw new KeyNotFoundException("Game not found.");
            }

            var evidence = await _db.GameProofEvidence
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.Id == command.EvidenceId,
                    cancellationToken);

            if (evidence is null)
            {
                throw new KeyNotFoundException(
                    "Submitted Game proof not found.");
            }

            if (evidence.GameId != command.GameId ||
                evidence.AttemptId != command.AttemptId ||
                evidence.StepNumber != command.StepNumber)
            {
                throw new InvalidOperationException(
                    "Proof does not match Game, attempt or stage.");
            }

            var attempt = await _db.GameAttempts
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.Id == command.AttemptId &&
                         x.GameId == command.GameId,
                    cancellationToken);

            if (attempt is null)
            {
                throw new KeyNotFoundException(
                    "Game attempt not found.");
            }

            var progress = await _db.GameAttemptProgress
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.AttemptId == command.AttemptId,
                    cancellationToken);

            if (progress is null ||
                progress.GameId != command.GameId ||
                progress.PlayerUserId != attempt.PlayerUserId)
            {
                throw new InvalidOperationException(
                    "Game attempt progress is invalid.");
            }

            // A retry must not execute the transition twice.
            var existing = await _db.GameProofReviewDecisions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.DecisionId == command.DecisionId,
                    cancellationToken);

            if (existing is not null)
            {
                if (existing.EvidenceId != command.EvidenceId ||
                    existing.IsApproved != command.Approved ||
                    existing.ReviewedAtUtc != reviewedAtUtc ||
                    !string.Equals(
                        existing.ReviewerUserId,
                        reviewerId,
                        StringComparison.Ordinal) ||
                    !string.Equals(
                        existing.Reason,
                        reason,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "Decision ID already belongs to another review.");
                }

                var replayResult = await RestoreDecisionResultAsync(
                    existing,
                    evidence,
                    progress.TotalSteps,
                    command.GameId,
                    command.AttemptId,
                    cancellationToken);

                await transaction.CommitAsync(cancellationToken);
                return replayResult;
            }

            var gameRepository = new SqlGameRepository(_db);
            var game = await gameRepository.GetByIdAsync(
                command.GameId,
                cancellationToken);

            if (game is null)
            {
                throw new KeyNotFoundException("Game not found.");
            }

            GamePlayRules.EnsureCanStart(
                game,
                attempt.PlayerUserId,
                reviewedAtUtc);

            if (!game.ApprovedAtUtc.HasValue ||
                reviewedAtUtc < game.ApprovedAtUtc.Value)
            {
                throw new InvalidOperationException(
                    "Game approval is not effective.");
            }

            if (!attempt.DeadlineUtc.HasValue ||
                evidence.SubmittedAtUtc < attempt.StartedAtUtc ||
                evidence.SubmittedAtUtc >= attempt.DeadlineUtc.Value ||
                evidence.SubmittedAtUtc > reviewedAtUtc)
            {
                throw new InvalidOperationException(
                    "Proof was not submitted during the active attempt.");
            }

            if (progress.Status !=
                    GameProgressStatus.WaitingForVerification ||
                progress.CurrentStepNumber != command.StepNumber ||
                progress.TotalSteps != game.DraftSteps.Count ||
                !game.DraftSteps.Any(x =>
                    x.GameId == command.GameId &&
                    x.StepNumber == command.StepNumber))
            {
                throw new InvalidOperationException(
                    "Game stage is not awaiting verification.");
            }

            // Require exactly one unreviewed proof for this stage.
            var pendingProofIds = await _db.GameProofEvidence
                .AsNoTracking()
                .Where(x =>
                    x.GameId == command.GameId &&
                    x.AttemptId == command.AttemptId &&
                    x.StepNumber == command.StepNumber &&
                    !_db.GameProofReviewDecisions.Any(d =>
                        d.EvidenceId == x.Id))
                .Select(x => x.Id)
                .Take(2)
                .ToListAsync(cancellationToken);

            if (pendingProofIds.Count != 1 ||
                pendingProofIds[0] != command.EvidenceId)
            {
                throw new InvalidOperationException(
                    "Game stage must have exactly one pending proof.");
            }

            bool finalApproval = command.Approved &&
                progress.CurrentStepNumber == progress.TotalSteps;
            GameCompletionResultRow? completion = null;
            List<GameCompletionEvidenceRow>? completionEvidence = null;
            if (finalApproval)
            {
                if (!attempt.DeadlineUtc.HasValue)
                    throw new InvalidOperationException("Attempt deadline is unavailable.");

                var priorApproved = await (
                    from proof in _db.GameProofEvidence.AsNoTracking()
                    join decision in _db.GameProofReviewDecisions.AsNoTracking()
                        on proof.Id equals decision.EvidenceId
                    where proof.AttemptId == command.AttemptId &&
                          proof.GameId == command.GameId && decision.IsApproved &&
                          proof.StepNumber < progress.TotalSteps
                    select proof).ToListAsync(cancellationToken);

                var allStageProofs = new List<GameProofEvidenceRow>(priorApproved) { evidence };
                for (var stageNumber = 1; stageNumber <= progress.TotalSteps; stageNumber++)
                {
                    var proofs = allStageProofs.Where(x => x.StepNumber == stageNumber).ToArray();
                    if (proofs.Length != 1 || proofs[0].SubmittedAtUtc < attempt.StartedAtUtc ||
                        proofs[0].SubmittedAtUtc >= attempt.DeadlineUtc.Value)
                        throw new InvalidOperationException("Every required Game stage must have exactly one timely approved proof.");
                }

                var completionId = Guid.NewGuid();
                completion = new GameCompletionResultRow
                {
                    Id = completionId, GameId = command.GameId, AttemptId = command.AttemptId,
                    PlayerUserId = attempt.PlayerUserId, AttemptStartedAtUtc = attempt.StartedAtUtc,
                    AttemptDeadlineUtc = attempt.DeadlineUtc.Value,
                    CompletedAtUtc = evidence.SubmittedAtUtc,
                    Status = GameCompletionResultStatus.PendingAdmin
                };
                completionEvidence = allStageProofs.Select(x => new GameCompletionEvidenceRow
                { CompletionResultId = completionId, EvidenceId = x.Id, AttemptId = command.AttemptId }).ToList();
            }

            int nextRejectionCount =
                progress.RejectedEvidenceCount +
                (command.Approved ? 0 : 1);

            int nextStep = command.Approved && !finalApproval
                ? progress.CurrentStepNumber + 1
                : progress.CurrentStepNumber;

            var nextStatus = finalApproval
                ? GameProgressStatus.Completed
                : command.Approved
                    ? GameProgressStatus.InProgress
                : nextRejectionCount >= 3
                    ? GameProgressStatus.Rejected
                    : GameProgressStatus.InProgress;

            // Conditional update protects the expected
            // progress state within this transaction.
            int updated = await _db.GameAttemptProgress
                .Where(x =>
                    x.AttemptId == command.AttemptId &&
                    x.GameId == command.GameId &&
                    x.Status ==
                        GameProgressStatus.WaitingForVerification &&
                    x.CurrentStepNumber == command.StepNumber &&
                    x.RejectedEvidenceCount ==
                        progress.RejectedEvidenceCount)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            x => x.CurrentStepNumber, nextStep)
                        .SetProperty(
                            x => x.RejectedEvidenceCount,
                            nextRejectionCount)
                        .SetProperty(
                            x => x.Status, nextStatus),
                    cancellationToken);

            if (updated != 1)
            {
                throw new DbUpdateConcurrencyException(
                    "Game progress changed during review.");
            }

            var decisionRow = new GameProofReviewDecisionRow
            {
                DecisionId = command.DecisionId,
                EvidenceId = command.EvidenceId,
                ReviewerUserId = reviewerId,
                IsApproved = command.Approved,
                Reason = reason,
                ReviewedAtUtc = reviewedAtUtc,
                CorrelationId = command.DecisionId
            };

            try
            {
                _db.GameProofReviewDecisions.Add(decisionRow);
                if (completion is not null && completionEvidence is not null)
                {
                    _db.GameCompletionResults.Add(completion);
                    _db.GameCompletionEvidence.AddRange(completionEvidence);
                }

                await _db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                _db.Entry(decisionRow).State = EntityState.Detached;
            }

            return new GameStageProofDecisionResultDto(
                DecisionId: command.DecisionId,
                GameId: command.GameId,
                AttemptId: command.AttemptId,
                EvidenceId: command.EvidenceId,
                StepNumber: command.StepNumber,
                Approved: command.Approved,
                ReviewerUserId: reviewerId,
                Reason: reason,
                ReviewedAtUtc: reviewedAtUtc,
                CurrentStepNumber: nextStep,
                ProgressStatus: nextStatus,
                RejectedEvidenceCount: nextRejectionCount);
        });
    }

    private async Task<GameStageProofDecisionResultDto>
        RestoreDecisionResultAsync(
            GameProofReviewDecisionRow decision,
            GameProofEvidenceRow evidence,
            int totalSteps,
            Guid gameId,
            Guid attemptId,
            CancellationToken cancellationToken)
    {
        // Reconstruct the original transition snapshot
        // from immutable review and evidence history.
        var history = await (
            from review in _db.GameProofReviewDecisions.AsNoTracking()
            join proof in _db.GameProofEvidence.AsNoTracking()
                on review.EvidenceId equals proof.Id
            where proof.AttemptId == attemptId
            select new
            {
                review.DecisionId,
                review.IsApproved,
                proof.StepNumber,
                review.ReviewedAtUtc
            }).ToListAsync(cancellationToken);

        // Equal timestamps on different retakes cannot
        // establish an unambiguous rejection ordering.
        if (history.Any(x =>
            x.DecisionId != decision.DecisionId &&
            x.StepNumber == evidence.StepNumber &&
            x.ReviewedAtUtc == decision.ReviewedAtUtc))
        {
            throw new InvalidOperationException(
                "Original review snapshot cannot be " +
                "reconstructed unambiguously.");
        }

        bool finalApproval = decision.IsApproved && evidence.StepNumber == totalSteps;

        int rejectedCount = history.Count(x =>
            !x.IsApproved &&
            (x.StepNumber < evidence.StepNumber ||
             (x.StepNumber == evidence.StepNumber &&
              (x.ReviewedAtUtc < decision.ReviewedAtUtc ||
               x.DecisionId == decision.DecisionId))));

        int resultStep = decision.IsApproved && !finalApproval
            ? evidence.StepNumber + 1
            : evidence.StepNumber;

        var resultStatus = finalApproval
            ? GameProgressStatus.Completed
            : !decision.IsApproved &&
                           rejectedCount >= 3
            ? GameProgressStatus.Rejected
            : GameProgressStatus.InProgress;

        return new GameStageProofDecisionResultDto(
            DecisionId: decision.DecisionId,
            GameId: gameId,
            AttemptId: attemptId,
            EvidenceId: evidence.Id,
            StepNumber: evidence.StepNumber,
            Approved: decision.IsApproved,
            ReviewerUserId: decision.ReviewerUserId,
            Reason: decision.Reason,
            ReviewedAtUtc: decision.ReviewedAtUtc,
            CurrentStepNumber: resultStep,
            ProgressStatus: resultStatus,
            RejectedEvidenceCount: rejectedCount);
    }
}
