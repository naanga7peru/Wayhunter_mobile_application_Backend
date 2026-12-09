
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Validators;

namespace Wayhunter.Application.Modules.Games.Services;

public sealed class GameClueMediaOwnershipService
{
    private readonly IGameClueMediaAccessVerifier _verifier;

    public GameClueMediaOwnershipService(
        IGameClueMediaAccessVerifier verifier)
    {
        _verifier = verifier
            ?? throw new ArgumentNullException(
                nameof(verifier));
    }

    // =====================================
    // VERIFY CREATOR'S CLUE MEDIA
    // =====================================

    public async Task ValidateCreatorClueMediaAsync(
        string creatorUserId,
        CreateGameDraftDto draft,
        Guid gameId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(creatorUserId))
        {
            throw new ArgumentException(
                "Creator User ID is required.",
                nameof(creatorUserId));
        }

        // Validate title, duration, stage order
        // and required hints first.
        GameDraftValidator.Validate(draft);

        foreach (var stage in draft.Stages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Text-only clues do not need media checks.
            if (string.IsNullOrWhiteSpace(stage.PhotoMediaId))
                continue;

            var mediaId = stage.PhotoMediaId.Trim();

            if (gameId == Guid.Empty || stage.StepNumber <= 0)
                throw new UnauthorizedAccessException("Game clue media requires an existing game and stage.");

            // The verifier must confirm:
            // - Media exists and is ready
            // - Media belongs to this creator
            // - Media is allowed as a game clue
            // - Media is NOT private player proof
            var allowed = await _verifier
                .IsUsableCreatorClueMediaAsync(
                    new GameCreatorClueMediaScope(mediaId, creatorUserId, gameId, stage.StepNumber),
                    cancellationToken);

            if (!allowed)
            {
                throw new UnauthorizedAccessException(
                    "Game clue media is not authorized.");
            }
        }
    }
}
