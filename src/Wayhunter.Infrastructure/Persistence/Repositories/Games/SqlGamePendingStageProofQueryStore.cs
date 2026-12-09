using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

public sealed class SqlGamePendingStageProofQueryStore(WayhunterSharedDbContext db)
    : IGamePendingStageProofQueryStore
{
    public async Task<IReadOnlyList<GamePendingStageProofDto>> GetPendingStageProofsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await (from evidence in db.GameProofEvidence.AsNoTracking()
            join game in db.Games.AsNoTracking() on evidence.GameId equals game.Id
            join attempt in db.GameAttempts.AsNoTracking() on new { evidence.AttemptId, evidence.GameId }
                equals new { AttemptId = attempt.Id, attempt.GameId }
            where !db.GameProofReviewDecisions.Any(decision => decision.EvidenceId == evidence.Id)
            orderby evidence.SubmittedAtUtc, evidence.Id
            select new GamePendingStageProofDto(game.Id, game.Title, attempt.PlayerUserId, attempt.Id,
                evidence.Id, evidence.StepNumber, evidence.MediaId, evidence.SubmittedAtUtc,
                attempt.StartedAtUtc, attempt.DeadlineUtc ?? attempt.StartedAtUtc))
            .ToListAsync(cancellationToken);
        return rows;
    }
}
