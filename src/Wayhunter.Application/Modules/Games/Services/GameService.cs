
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Validators;
using Wayhunter.Domain.Modules.Games.Entities;
using Wayhunter.Domain.Modules.Games.Enums;

namespace Wayhunter.Application.Modules.Games.Services;

public sealed class GameService
{
    private readonly IGameRepository _gameRepository;
    private readonly IGameDraftCreateOperationStore? _createOperations;

    public GameService(
        IGameRepository gameRepository,
        IGameDraftCreateOperationStore? createOperations = null)
    {
        _gameRepository = gameRepository
            ?? throw new ArgumentNullException(
                nameof(gameRepository));
        _createOperations = createOperations;
    }

    // =====================================
    // CREATE GAME DRAFT
    // =====================================

    public async Task<Game> CreateGameDraftAsync(
        string creatorUserId,
        CreateGameDraftDto request,
        CancellationToken cancellationToken = default)
    {
        var game = BuildValidatedDraft(
            Guid.NewGuid(),
            creatorUserId,
            request);

        await _gameRepository.AddAsync(
            game,
            cancellationToken);

        return game;
    }

    public async Task<Game> CreateGameDraftIdempotentlyAsync(
        string creatorUserId,
        CreateGameDraftDto request,
        string idempotencyKey,
        byte[] payloadHash,
        CancellationToken cancellationToken = default)
    {
        if (_createOperations is null)
            throw new InvalidOperationException("Durable draft idempotency is not configured.");
        var game = BuildValidatedDraft(Guid.NewGuid(), creatorUserId, request);
        return await _createOperations.CreateOrReplayAsync(
            game, idempotencyKey, payloadHash, cancellationToken);
    }

    // =====================================
    // READ GAME DRAFT
    // =====================================

    public async Task<Game> GetGameDraftAsync(
        Guid gameId,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (gameId == Guid.Empty)
            throw new ArgumentException(
                "Game ID is required.",
                nameof(gameId));

        if (string.IsNullOrWhiteSpace(actorUserId))
            throw new ArgumentException(
                "User ID is required.",
                nameof(actorUserId));

        var game = await _gameRepository.GetByIdAsync(
            gameId,
            cancellationToken);

        if (game is null)
            throw new KeyNotFoundException(
                "Game not found.");

        if (!string.Equals(
            game.CreatorUserId,
            actorUserId,
            StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException(
                "Only the creator can access this draft.");
        }

        if (game.Status != GameStatus.Draft)
            throw new InvalidOperationException(
                "Game is not in Draft status.");

        return game;
    }

    // =====================================
    // UPDATE GAME DRAFT
    // =====================================

    public async Task<Game> UpdateGameDraftAsync(
        Guid gameId,
        string actorUserId,
        CreateGameDraftDto request,
        CancellationToken cancellationToken = default,
        byte[]? expectedRevision = null)
    {
        // First verify that this user owns the draft.
        var existingGame = await GetGameDraftAsync(
            gameId,
            actorUserId,
            cancellationToken);

        // Compare the caller's ETag against the exact version loaded by the
        // repository instance that will perform the write. SQL additionally
        // checks that same rowversion again inside its update transaction.
        if (expectedRevision is not null &&
            (existingGame.PersistenceRevision is null ||
             !existingGame.PersistenceRevision.AsSpan().SequenceEqual(expectedRevision)))
        {
            throw new GameDraftRevisionConflictException();
        }

        // Validate the complete replacement BEFORE
        // changing the existing stored game.
        var validatedDraft = BuildValidatedDraft(
            existingGame.Id,
            actorUserId,
            request);

        // Update game details.
        existingGame.UpdateDraft(
            actorUserId,
            validatedDraft.Title!,
            validatedDraft.Description,
            validatedDraft.District,
            validatedDraft.DurationMinutes!.Value);
        existingGame.SetDraftLocation(actorUserId, validatedDraft.Latitude, validatedDraft.Longitude);

        // Update stages and clues.
        var preservedSteps = validatedDraft.DraftSteps.Select(step =>
            existingGame.DraftSteps.SingleOrDefault(old => old.StepNumber == step.StepNumber) ?? step).ToArray();
        var preservedHints = validatedDraft.DraftSteps.Select((step, index) =>
        {
            var newHint = validatedDraft.DraftHints.Single(h => h.GameStepId == step.Id);
            var savedStep = preservedSteps[index];
            var oldHint = existingGame.DraftHints.SingleOrDefault(h => h.GameStepId == savedStep.Id);
            return new GameHint(oldHint?.Id ?? newHint.Id, savedStep.Id, newHint.TextHint, newHint.PhotoMediaId);
        }).ToArray();
        existingGame.ReplaceDraftStages(actorUserId, preservedSteps, preservedHints);

        await _gameRepository.UpdateAsync(
            existingGame,
            cancellationToken);

        return existingGame;
    }

    // =====================================
    // BUILD AND VALIDATE DRAFT
    // =====================================

    private static Game BuildValidatedDraft(
        Guid gameId,
        string creatorUserId,
        CreateGameDraftDto request)
    {
        GameDraftValidator.Validate(request);

        var game = Game.CreateDraft(
            gameId,
            creatorUserId,
            request.Title,
            request.Description,
            request.District,
            request.DurationMinutes);
        game.SetDraftLocation(creatorUserId, request.Latitude, request.Longitude);

        var steps = new List<GameStep>();
        var hints = new List<GameHint>();

        foreach (var stageDto in request.Stages)
        {
            var step = new GameStep(
                Guid.NewGuid(),
                game.Id,
                stageDto.StepNumber);

            var hint = new GameHint(
                Guid.NewGuid(),
                step.Id,
                stageDto.TextHint,
                stageDto.PhotoMediaId);

            steps.Add(step);
            hints.Add(hint);
        }

        game.ReplaceDraftStages(
            creatorUserId,
            steps,
            hints);

        return game;
    }

    // =====================================
    // EXISTING PENDING GAME CREATION
    // =====================================

    public async Task<Game> CreatePendingGameAsync(
        string creatorUserId,
        CancellationToken cancellationToken = default)
    {
        var game = new Game(
            Guid.NewGuid(),
            creatorUserId);

        await _gameRepository.AddAsync(
            game,
            cancellationToken);

        return game;
    }

    // =====================================
    // EXISTING ADMIN APPROVAL
    // =====================================

    public async Task ApproveGameCreationAsync(
        Guid gameId,
        DateTimeOffset approvedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (gameId == Guid.Empty)
            throw new ArgumentException(
                "Game ID is required.",
                nameof(gameId));

        var game = await _gameRepository.GetByIdAsync(
            gameId,
            cancellationToken);

        if (game is null)
            throw new KeyNotFoundException(
                "Game not found.");

        game.ApproveCreation(approvedAtUtc);

        await _gameRepository.UpdateAsync(
            game,
            cancellationToken);
    }
}

public sealed class GameDraftRevisionConflictException()
    : Exception("The draft revision is stale.");
