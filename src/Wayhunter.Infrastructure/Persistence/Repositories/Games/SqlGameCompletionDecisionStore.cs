using System.Data;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

/// <summary>Persists the final Admin winner decision and its reward trigger inputs atomically.</summary>
public sealed class SqlGameCompletionDecisionStore(
    WayhunterSharedDbContext db,
    IGameStageProofDecisionAuthorizer authorizer) : IGameCompletionDecisionStore
{
    public async Task<GameCompletionDecisionResultDto> ApplyDecisionAsync(
        GameCompletionDecisionCommand command,
        string authenticatedReviewerUserId,
        DateTimeOffset reviewedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.DecisionId == Guid.Empty || command.CompletionResultId == Guid.Empty)
            throw new ArgumentException("Completion decision identifiers are required.");
        if (string.IsNullOrWhiteSpace(authenticatedReviewerUserId))
            throw new ArgumentException("Authenticated reviewer is required.");
        if (reviewedAtUtc == default || reviewedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Valid server UTC time is required.");
        var reviewerId = authenticatedReviewerUserId.Trim();
        var reason = string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim();
        if (!command.Approved && reason is null)
            throw new ArgumentException("A rejection reason is required.");
        if (reason is { Length: > 1000 })
            throw new ArgumentException("Decision reason exceeds 1000 characters.");
        if (!db.Database.IsSqlServer())
            throw new InvalidOperationException("Game completion decisions require SQL Server.");

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var completionSnapshot = await db.GameCompletionResults.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == command.CompletionResultId, cancellationToken);
            if (completionSnapshot is null) throw new KeyNotFoundException("Pending game completion was not found.");
            if (!await authorizer.IsAuthorizedAsync(reviewerId, completionSnapshot.GameId, cancellationToken))
                throw new UnauthorizedAccessException("Reviewer is not authorized for this Game.");

            var game = await db.Games.FromSqlInterpolated(
                    $"SELECT * FROM [dbo].[Games] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {completionSnapshot.GameId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (game is null) throw new KeyNotFoundException("Game was not found.");

            var prior = await db.GameResultDecisions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DecisionId == command.DecisionId, cancellationToken);
            if (prior is not null)
            {
                if (prior.GameId != completionSnapshot.GameId || prior.AttemptId != completionSnapshot.AttemptId ||
                    prior.IsApproved != command.Approved || prior.AdminUserId != reviewerId || prior.Reason != reason)
                    throw new InvalidOperationException("Decision ID already belongs to another review.");
                var current = await db.GameCompletionResults.AsNoTracking()
                    .SingleAsync(x => x.Id == command.CompletionResultId, cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return ToResult(prior, current);
            }

            var completion = await db.GameCompletionResults
                .SingleOrDefaultAsync(x => x.Id == command.CompletionResultId, cancellationToken);
            if (completion is null) throw new KeyNotFoundException("Game completion was not found.");
            if (completion.Status != GameCompletionResultStatus.PendingAdmin)
                throw new InvalidOperationException("Game completion is no longer pending Admin review.");
            if (command.Approved)
            {
                if (game.Status != GameStatus.Published || !game.ExpiresAtUtc.HasValue || reviewedAtUtc >= game.ExpiresAtUtc.Value)
                    throw new InvalidOperationException("Expired or unpublished games cannot receive a winning approval.");
                if (string.Equals(game.CreatorUserId, completion.PlayerUserId, StringComparison.Ordinal))
                    throw new InvalidOperationException("The game creator cannot be approved as its own winner.");
                if (await db.GameWinners.AnyAsync(x => x.GameId == completion.GameId, cancellationToken))
                    throw new InvalidOperationException("This game already has its one verified winner.");
            }

            completion.Status = command.Approved ? GameCompletionResultStatus.Approved : GameCompletionResultStatus.Rejected;
            var decision = new GameResultDecisionRow
            {
                DecisionId = command.DecisionId,
                GameId = completion.GameId,
                AttemptId = completion.AttemptId,
                AdminUserId = reviewerId,
                IsApproved = command.Approved,
                Reason = reason,
                OccurredAtUtc = reviewedAtUtc,
                CorrelationId = command.DecisionId
            };
            db.GameResultDecisions.Add(decision);
            if (command.Approved)
                db.GameWinners.Add(new GameWinnerRow
                {
                    GameId = completion.GameId,
                    AttemptId = completion.AttemptId,
                    PlayerUserId = completion.PlayerUserId,
                    ApprovedAtUtc = reviewedAtUtc,
                    ApprovedByUserId = reviewerId
                });
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToResult(decision, completion);
        });
    }

    private static GameCompletionDecisionResultDto ToResult(GameResultDecisionRow decision, GameCompletionResultRow completion) =>
        new(decision.DecisionId, completion.Id, completion.GameId, completion.AttemptId,
            completion.PlayerUserId, decision.IsApproved, decision.AdminUserId,
            decision.Reason, decision.OccurredAtUtc, completion.Status);
}
