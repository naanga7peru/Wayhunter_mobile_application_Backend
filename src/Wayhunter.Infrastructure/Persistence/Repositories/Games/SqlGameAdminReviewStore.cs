using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Services;
using Wayhunter.Domain.Modules.Games.Entities;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

public sealed class SqlGameAdminReviewStore : IGameApprovalStore, IGameModerationStore
{
    private readonly WayhunterSharedDbContext _db;
    private readonly SqlGameRepository _games;

    public SqlGameAdminReviewStore(WayhunterSharedDbContext db, SqlGameRepository games)
    {
        _db = db;
        _games = games;
    }

    public async Task<IReadOnlyList<GameAdminQueueItemDto>> GetPendingAsync(CancellationToken ct = default)
    {
        var rows = await (from game in _db.Games.AsNoTracking()
                          join user in _db.Users.AsNoTracking() on game.CreatorUserId equals user.UserId
                          where game.Status == GameStatus.PendingApproval && game.SubmittedAtUtc != null
                          orderby game.SubmittedAtUtc, game.Id
                          select new
                          {
                              game.Id,
                              game.CreatorUserId,
                              user.DisplayName,
                              game.Title,
                              game.Description,
                              game.District,
                              game.Latitude,
                              game.Longitude,
                              SubmittedAtUtc = game.SubmittedAtUtc
                          })
            .ToListAsync(ct);
        if (rows.Count == 0)
            return Array.Empty<GameAdminQueueItemDto>();

        var gameIds = rows.Select(row => row.Id).ToArray();
        var steps = await _db.GameSteps.AsNoTracking()
            .Where(step => gameIds.Contains(step.GameId))
            .OrderBy(step => step.GameId)
            .ThenBy(step => step.StepNumber)
            .Select(step => new { step.Id, step.GameId, step.StepNumber })
            .ToListAsync(ct);
        var stepIds = steps.Select(step => step.Id).ToArray();
        var hints = stepIds.Length == 0
            ? new Dictionary<Guid, (string? TextHint, string? PhotoMediaId)>()
            : await _db.GameHints.AsNoTracking()
                .Where(hint => stepIds.Contains(hint.GameStepId))
                .Select(hint => new { hint.GameStepId, hint.TextHint, hint.PhotoMediaId })
                .ToDictionaryAsync(hint => hint.GameStepId, hint => (hint.TextHint, hint.PhotoMediaId), ct);

        return rows.Select(row => new GameAdminQueueItemDto(
            row.Id,
            row.CreatorUserId,
            row.DisplayName,
            row.Title ?? string.Empty,
            row.SubmittedAtUtc!.Value,
            row.Description,
            row.District,
            steps.Where(step => step.GameId == row.Id)
                .Select(step => new GameAdminStageQueueItemDto(
                    step.StepNumber,
                    hints.GetValueOrDefault(step.Id).TextHint, hints.GetValueOrDefault(step.Id).PhotoMediaId))
                .ToArray(),
            Latitude: row.Latitude,
            Longitude: row.Longitude)).ToArray();
    }

    public async Task<string?> GetCreatorPictureReferenceAsync(
        Guid gameId,
        int stepNumber,
        Guid mediaId,
        CancellationToken ct = default)
    {
        if (gameId == Guid.Empty ||
            mediaId == Guid.Empty ||
            stepNumber <= 0 ||
            !_db.Database.IsSqlServer())
            return null;

        var picture = await (
            from p in _db.GameCreatorPictures.AsNoTracking()
            join g in _db.Games.AsNoTracking()
                on p.GameId equals g.Id
            join s in _db.GameSteps.AsNoTracking()
                on p.GameId equals s.GameId
            join h in _db.GameHints.AsNoTracking()
                on s.Id equals h.GameStepId
            where g.Id == gameId
                && g.Status == GameStatus.PendingApproval
                && g.SubmittedAtUtc != null
                && p.MediaId == mediaId
                && p.CreatorUserId == g.CreatorUserId
                && p.StepNumber == stepNumber
                && s.StepNumber == stepNumber
                && h.PhotoMediaId == mediaId.ToString("D")
                && p.VerificationStatus == 1
                && p.VerifiedAtUtc != null
                && p.RevokedAtUtc == null
            select new
            {
                p.PrivateMediaReference,
                p.ReservationId
            })
            .SingleOrDefaultAsync(ct);

        if (picture is null)
            return null;

        var expectedReference =
            $"cloudinary:authenticated:image:wayhunter/games/creator/{gameId:D}/{stepNumber}/{picture.ReservationId:D}";

        return string.Equals(
            picture.PrivateMediaReference,
            expectedReference,
            StringComparison.Ordinal)
                ? picture.PrivateMediaReference
                : null;
    }

    public async Task<CoinRewardGrantRequest> ApproveAndEnqueueCreatorRewardAsync(
        GameApprovalCommand command, CancellationToken ct = default)
    {
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var tx = await _db.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.Serializable, ct);
                var existing = await _db.GameCreationApprovals.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.GameId == command.GameId, ct);
                if (existing is not null)
                {
                    if (existing.AdminUserId != command.AdminUserId || existing.ApprovalRecordId != command.ApprovalRecordId ||
                        existing.RewardEventId != command.RewardEventId || existing.CorrelationId != command.CorrelationId)
                        throw new InvalidOperationException("Game already has a different approval decision.");
                    var approved = await _games.GetByIdAsync(command.GameId, ct)
                        ?? throw new KeyNotFoundException("Game not found.");
                    await tx.CommitAsync(ct);
                    return GameCreatorApprovalRewardFactory.Create(approved, existing.ApprovalRecordId,
                        existing.RewardEventId, existing.CorrelationId, existing.RewardRuleVersion);
                }

                var game = await _games.GetByIdAsync(command.GameId, ct)
                    ?? throw new KeyNotFoundException("Game not found.");
                if (game.SubmittedAtUtc is null)
                    throw new InvalidOperationException("Only submitted games can be approved.");
                game.ApproveCreation(command.ApprovedAtUtc);
                var row = await _db.Games.FromSqlInterpolated(
                    $"SELECT * FROM [dbo].[Games] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {command.GameId}").SingleAsync(ct);
                if (row.Status != GameStatus.PendingApproval)
                    throw new InvalidOperationException("Game is not pending Admin review.");
                row.Status = game.Status;
                row.ApprovedAtUtc = game.ApprovedAtUtc;
                row.ExpiresAtUtc = game.ExpiresAtUtc;
                row.LastModeratedAtUtc = command.ApprovedAtUtc;
                _db.GameCreationApprovals.Add(new GameCreationApprovalRow
                {
                    ApprovalRecordId = command.ApprovalRecordId, GameId = command.GameId,
                    AdminUserId = command.AdminUserId, ApprovedAtUtc = command.ApprovedAtUtc,
                    RewardEventId = command.RewardEventId, CorrelationId = command.CorrelationId,
                    RewardRuleVersion = command.RewardRuleVersion
                });
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return GameCreatorApprovalRewardFactory.Create(game, command.ApprovalRecordId,
                    command.RewardEventId, command.CorrelationId, command.RewardRuleVersion);
            }
            catch
            {
                _db.ChangeTracker.Clear();
                throw;
            }
        });
    }

    public async Task<GameModerationAuditRecord> ApplyAsync(GameModerationCommand command, CancellationToken ct = default)
    {
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var tx = await _db.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.Serializable, ct);
                var prior = await _db.GameModerationDecisions.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DecisionId == command.DecisionId, ct);
                if (prior is not null)
                {
                    if (prior.GameId != command.GameId || prior.AdminUserId != command.AdminUserId || prior.Action != command.Action ||
                        prior.Reason != command.Reason || prior.CorrelationId != command.CorrelationId)
                        throw new InvalidOperationException("Decision ID was used for a different moderation request.");
                    await tx.CommitAsync(ct);
                    return ToAudit(prior);
                }
                var game = await _games.GetByIdAsync(command.GameId, ct)
                    ?? throw new KeyNotFoundException("Game not found.");
                switch (command.Action)
                {
                    case GameModerationAction.Reject: game.RejectCreation(command.Reason, command.OccurredAtUtc); break;
                    case GameModerationAction.Flag: game.FlagForReview(command.Reason, command.OccurredAtUtc); break;
                    case GameModerationAction.Disable: game.DisableGame(command.Reason, command.OccurredAtUtc); break;
                    default: throw new ArgumentException("Unsupported moderation action.");
                }
                var row = await _db.Games.FromSqlInterpolated(
                    $"SELECT * FROM [dbo].[Games] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {command.GameId}").SingleAsync(ct);
                if (command.Action == GameModerationAction.Reject && row.Status != GameStatus.PendingApproval)
                    throw new InvalidOperationException("Game is not pending Admin review.");
                row.Status = game.Status;
                row.IsFlaggedForReview = game.IsFlaggedForReview;
                row.FlagReason = game.FlagReason;
                row.RejectionReason = game.RejectionReason;
                row.DisabledReason = game.DisabledReason;
                row.LastModeratedAtUtc = game.LastModeratedAtUtc;
                var audit = new GameModerationDecisionRow
                {
                    DecisionId = command.DecisionId, GameId = game.Id, AdminUserId = command.AdminUserId,
                    Action = command.Action, Reason = command.Reason.Trim(), OccurredAtUtc = command.OccurredAtUtc,
                    ResultingStatus = game.Status, CorrelationId = command.CorrelationId
                };
                _db.GameModerationDecisions.Add(audit);
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return ToAudit(audit);
            }
            catch
            {
                _db.ChangeTracker.Clear();
                throw;
            }
        });
    }

    private static GameModerationAuditRecord ToAudit(GameModerationDecisionRow row) => new(
        row.DecisionId, row.GameId, row.AdminUserId, row.Action, row.Reason,
        row.OccurredAtUtc, row.ResultingStatus, row.CorrelationId);
}
