
using System.Collections.Generic;

namespace Wayhunter.Application.Modules.Games.Dtos;

public sealed record CreateGameDraftDto(
    string Title,
    string? Description,
    string District,
    int DurationMinutes,
    IReadOnlyList<GameDraftStageDto> Stages,
    double? Latitude = null,
    double? Longitude = null
);
