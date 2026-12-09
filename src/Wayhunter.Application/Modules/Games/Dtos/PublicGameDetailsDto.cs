namespace Wayhunter.Application.Modules.Games.Dtos;

/// <summary>Safe public metadata for a currently playable Game.</summary>
public sealed record PublicGameDetailsDto(
    Guid GameId,
    string Title,
    string? Description,
    string? District,
    int DurationMinutes,
    DateTimeOffset PublishedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    int StageCount);
