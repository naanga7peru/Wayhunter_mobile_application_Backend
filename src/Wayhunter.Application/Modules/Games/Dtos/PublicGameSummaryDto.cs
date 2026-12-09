
using System;

namespace Wayhunter.Application.Modules.Games.Dtos;

public sealed record PublicGameSummaryDto(
    Guid GameId,
    string Title,
    string? Description,
    string? District,
    int DurationMinutes,
    DateTimeOffset PublishedAtUtc,
    DateTimeOffset ExpiresAtUtc
);
