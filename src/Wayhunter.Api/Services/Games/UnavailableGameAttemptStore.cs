using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;

namespace Wayhunter.Api.Services.Games;

/// <summary>Fail-closed runtime provider until the approved durable M5 attempt store is configured.</summary>
public sealed class UnavailableGameAttemptStore : IStartGameAttemptStore, ICurrentGameStageQueryStore
{
    public Task<StartGameAttemptResultDto> StartOrResumeAsync(
        Guid gameId,
        string playerUserId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        Task.FromException<StartGameAttemptResultDto>(
            new GameAttemptPersistenceUnavailableException("Durable Game attempt persistence is not configured."));

    public Task<CurrentGameStageDto> GetCurrentStageAsync(
        Guid gameId,
        Guid attemptId,
        string playerUserId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        Task.FromException<CurrentGameStageDto>(
            new GameAttemptPersistenceUnavailableException("Durable Game stage reads are not configured."));
}
