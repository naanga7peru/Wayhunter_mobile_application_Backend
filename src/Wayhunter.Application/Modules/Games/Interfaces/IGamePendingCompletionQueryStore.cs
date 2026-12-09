using Wayhunter.Application.Modules.Games.Dtos;

namespace Wayhunter.Application.Modules.Games.Interfaces;

public interface IGamePendingCompletionQueryStore
{
    Task<IReadOnlyList<GamePendingCompletionDto>> GetPendingCompletionsAsync(
        CancellationToken cancellationToken = default);
}
