namespace Wayhunter.Application.Modules.Games.Dtos;

public sealed record GamePendingCompletionEvidenceDto(
    Guid EvidenceId, int StepNumber, string MediaId, DateTimeOffset SubmittedAtUtc);

public sealed record GamePendingCompletionDto(
    Guid CompletionResultId, Guid GameId, string GameTitle, Guid AttemptId,
    string PlayerUserId, DateTimeOffset CompletedAtUtc,
    IReadOnlyList<GamePendingCompletionEvidenceDto> Evidence);
