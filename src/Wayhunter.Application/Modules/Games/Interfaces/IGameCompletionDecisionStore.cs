using Wayhunter.Application.Modules.Games.Dtos;

namespace Wayhunter.Application.Modules.Games.Interfaces;

public interface IGameCompletionDecisionStore
{
    Task<GameCompletionDecisionResultDto> ApplyDecisionAsync(
        GameCompletionDecisionCommand command, string authenticatedReviewerUserId,
        DateTimeOffset reviewedAtUtc, CancellationToken cancellationToken = default);
}
