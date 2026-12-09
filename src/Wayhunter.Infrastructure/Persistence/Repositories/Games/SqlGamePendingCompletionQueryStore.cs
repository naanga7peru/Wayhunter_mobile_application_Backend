using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

public sealed class SqlGamePendingCompletionQueryStore(WayhunterSharedDbContext db)
    : IGamePendingCompletionQueryStore
{
    public async Task<IReadOnlyList<GamePendingCompletionDto>> GetPendingCompletionsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await (from completion in db.GameCompletionResults.AsNoTracking()
                          join game in db.Games.AsNoTracking() on completion.GameId equals game.Id
                          where completion.Status == GameCompletionResultStatus.PendingAdmin
                          orderby completion.CompletedAtUtc
                          select new { completion.Id, completion.GameId, GameTitle = game.Title,
                              completion.AttemptId, completion.PlayerUserId, completion.CompletedAtUtc })
            .ToListAsync(cancellationToken);
        var results = new List<GamePendingCompletionDto>(rows.Count);
        foreach (var row in rows)
        {
            var evidence = await (from link in db.GameCompletionEvidence.AsNoTracking()
                                  join proof in db.GameProofEvidence.AsNoTracking()
                                      on new { link.EvidenceId, link.AttemptId } equals new { EvidenceId = proof.Id, proof.AttemptId }
                                  where link.CompletionResultId == row.Id
                                  orderby proof.StepNumber
                                  select new GamePendingCompletionEvidenceDto(
                                      proof.Id, proof.StepNumber, proof.MediaId, proof.SubmittedAtUtc))
                .ToListAsync(cancellationToken);
            results.Add(new GamePendingCompletionDto(row.Id, row.GameId,
                string.IsNullOrWhiteSpace(row.GameTitle) ? "Untitled game" : row.GameTitle,
                row.AttemptId, row.PlayerUserId, row.CompletedAtUtc, evidence));
        }
        return results;
    }
}
