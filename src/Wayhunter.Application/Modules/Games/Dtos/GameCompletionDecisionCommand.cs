namespace Wayhunter.Application.Modules.Games.Dtos;

using Wayhunter.Domain.Modules.Games.Enums;

public sealed record GameCompletionDecisionCommand(
    Guid DecisionId, Guid CompletionResultId, bool Approved, string? Reason);

public sealed record GameCompletionDecisionResultDto(
    Guid DecisionId, Guid CompletionResultId, Guid GameId, Guid AttemptId,
    string PlayerUserId, bool Approved, string ReviewerUserId,
    string? Reason, DateTimeOffset ReviewedAtUtc,
    GameCompletionResultStatus Status);
