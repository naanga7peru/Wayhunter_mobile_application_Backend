using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Domain.Modules.CoinsWallet.Enums;
using Wayhunter.Domain.Modules.CoinsWallet.Rules;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

/// <summary>Read-only queries over the existing M5 SQL mappings.</summary>
public sealed class SqlGamesReadRepository :
    IAvailableGamesQueryStore,
    IPublicGameDetailsQueryStore,
    IMyGameAttemptsQueryStore,
    IMyGamesQueryStore,
    ICurrentGameStageQueryStore
{
    private readonly WayhunterSharedDbContext _db;

    public SqlGamesReadRepository(WayhunterSharedDbContext db) =>
        _db = db ?? throw new ArgumentNullException(nameof(db));

    public async Task<IReadOnlyList<PublicGameSummaryDto>> GetAvailableGamesAsync(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default,
        string? district = null)
    {
        EnsureSqlServerAndUtc(nowUtc);

        var games = _db.Games.AsNoTracking()
            .Where(game => game.Status == GameStatus.Published &&
                !game.IsFlaggedForReview &&
                game.SubmittedAtUtc.HasValue &&
                game.ApprovedAtUtc.HasValue &&
                game.ExpiresAtUtc.HasValue &&
                game.ApprovedAtUtc.Value <= nowUtc &&
                game.ExpiresAtUtc.Value > nowUtc &&
                game.Title != null && game.Title.Trim() != "" &&
                game.DurationMinutes > 0);

        if (!string.IsNullOrWhiteSpace(district))
        {
            var normalizedDistrict = district.Trim().ToUpperInvariant();
            games = games.Where(game => game.District != null &&
                game.District.Trim().ToUpper() == normalizedDistrict);
        }

        return await games
            .Where(game => !_db.GameWinners.Any(winner => winner.GameId == game.Id))
            .OrderBy(game => game.ApprovedAtUtc)
            .ThenBy(game => game.Id)
            .Select(game => new PublicGameSummaryDto(
                game.Id,
                game.Title!,
                game.Description,
                game.District,
                game.DurationMinutes!.Value,
                game.ApprovedAtUtc!.Value,
                game.ExpiresAtUtc!.Value))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<PublicGameDetailsDto?> GetPublicGameAsync(
        Guid gameId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        EnsureSqlServerAndUtc(nowUtc);
        if (gameId == Guid.Empty)
            return null;

        return await _db.Games.AsNoTracking()
            .Where(game => game.Id == gameId &&
                game.Status == GameStatus.Published &&
                !game.IsFlaggedForReview &&
                game.SubmittedAtUtc.HasValue &&
                game.ApprovedAtUtc.HasValue &&
                game.ExpiresAtUtc.HasValue &&
                game.ApprovedAtUtc.Value <= nowUtc &&
                game.ExpiresAtUtc.Value > nowUtc &&
                game.Title != null && game.Title.Trim() != "" &&
                game.DurationMinutes > 0)
            .Where(game => !_db.GameWinners.Any(winner => winner.GameId == game.Id))
            .Select(game => new PublicGameDetailsDto(
                game.Id,
                game.Title!,
                game.Description,
                game.District,
                game.DurationMinutes!.Value,
                game.ApprovedAtUtc!.Value,
                game.ExpiresAtUtc!.Value,
                _db.GameSteps.Count(step => step.GameId == game.Id)))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MyGameAttemptDto>> GetMyAttemptsAsync(
        string playerUserId,
        CancellationToken cancellationToken = default)
    {
        EnsureSqlServer();
        if (string.IsNullOrWhiteSpace(playerUserId))
            throw new ArgumentException("Player ID is required.", nameof(playerUserId));

        const CoinRewardType winnerReward = CoinRewardType.GameWinnerApproved;
        var expectedReward = CoinRewardRules.GetAmount(winnerReward);
        return await (
            from attempt in _db.GameAttempts.AsNoTracking()
            join progress in _db.GameAttemptProgress.AsNoTracking()
                on new { attempt.Id, attempt.GameId, attempt.PlayerUserId }
                equals new { Id = progress.AttemptId, progress.GameId, progress.PlayerUserId }
            where attempt.PlayerUserId == playerUserId
            let isVerifiedWinner = progress.Status == GameProgressStatus.Completed &&
                _db.GameWinners.Any(winner =>
                    winner.GameId == attempt.GameId &&
                    winner.AttemptId == attempt.Id &&
                    winner.PlayerUserId == attempt.PlayerUserId &&
                    _db.GameResultDecisions.Any(decision =>
                        decision.GameId == winner.GameId &&
                        decision.AttemptId == winner.AttemptId &&
                        decision.IsApproved))
            // The immutable reward ledger and wallet balance commit together.
            // A winner decision alone cannot show a posted credit.
            let rewardCoins = isVerifiedWinner
                ? (from entry in _db.CoinLedgerEntries
                   join wallet in _db.CoinWallets on entry.WalletId equals wallet.Id
                   where wallet.UserId == attempt.PlayerUserId &&
                       entry.RewardType == winnerReward &&
                       entry.SourceRecordId == attempt.GameId.ToString().ToLower() &&
                       entry.DeltaCoins == expectedReward
                   select (int?)entry.DeltaCoins).FirstOrDefault()
                : null
            orderby attempt.StartedAtUtc descending, attempt.Id
            select new MyGameAttemptDto(
                attempt.Id,
                attempt.GameId,
                attempt.StartedAtUtc,
                attempt.DeadlineUtc,
                progress.Status,
                progress.CurrentStepNumber,
                progress.TotalSteps,
                isVerifiedWinner,
                rewardCoins))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<CurrentGameStageDto> GetCurrentStageAsync(
        Guid gameId,
        Guid attemptId,
        string playerUserId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        EnsureSqlServerAndUtc(nowUtc);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerUserId);
        if (gameId == Guid.Empty || attemptId == Guid.Empty)
            throw new ArgumentException("Game and attempt IDs are required.");

        var owner = playerUserId.Trim();
        // Select the scope, eligibility, current step and its hints together.
        // A separate hint query could observe a different progress state.
        var rows = await (
            from attempt in _db.GameAttempts.AsNoTracking()
            join progress in _db.GameAttemptProgress.AsNoTracking()
                on new { Id = attempt.Id, attempt.GameId, attempt.PlayerUserId }
                equals new { Id = progress.AttemptId, progress.GameId, progress.PlayerUserId }
            join game in _db.Games.AsNoTracking() on attempt.GameId equals game.Id
            join step in _db.GameSteps.AsNoTracking()
                on new { attempt.GameId, Step = progress.CurrentStepNumber }
                equals new { step.GameId, Step = step.StepNumber }
            join hint in _db.GameHints.AsNoTracking() on step.Id equals hint.GameStepId
            where attempt.Id == attemptId && attempt.GameId == gameId &&
                attempt.PlayerUserId == owner &&
                game.CreatorUserId != owner &&
                game.Status == GameStatus.Published && !game.IsFlaggedForReview &&
                game.SubmittedAtUtc != null && game.ApprovedAtUtc <= nowUtc &&
                game.ExpiresAtUtc > nowUtc && game.DurationMinutes > 0 &&
                !_db.GameWinners.Any(winner => winner.GameId == game.Id) &&
                attempt.StartedAtUtc <= nowUtc && attempt.DeadlineUtc > nowUtc &&
                progress.CurrentStepNumber > 0 && progress.CurrentStepNumber <= progress.TotalSteps &&
                (progress.Status == GameProgressStatus.InProgress ||
                    progress.Status == GameProgressStatus.WaitingForVerification)
            orderby hint.Id
            select new
            {
                attempt.PlayerUserId,
                ProgressOwner = progress.PlayerUserId,
                StepId = step.Id,
                progress.CurrentStepNumber,
                progress.TotalSteps,
                progress.Status,
                Deadline = attempt.DeadlineUtc!.Value,
                hint.TextHint,
                hint.PhotoMediaId
            }).ToArrayAsync(cancellationToken);

        var current = rows.FirstOrDefault();
        // SQL collation may match different casing or trailing spaces.
        if (current is null ||
            !string.Equals(current.PlayerUserId, owner, StringComparison.Ordinal) ||
            !string.Equals(current.ProgressOwner, owner, StringComparison.Ordinal))
        {
            throw new KeyNotFoundException("No current stage for this attempt.");
        }

        return new CurrentGameStageDto(attemptId, gameId, current.StepId,
            current.CurrentStepNumber, current.TotalSteps, current.Status, current.Deadline,
            rows.Select(hint => new CurrentStageHintDto(hint.TextHint, hint.PhotoMediaId)).ToArray());
    }

    public async Task<string?> GetPlayerCluePictureReferenceAsync(
        Guid gameId,
        Guid attemptId,
        string playerUserId,
        int stepNumber,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        EnsureSqlServerAndUtc(nowUtc);

        if (gameId == Guid.Empty ||
            attemptId == Guid.Empty ||
            string.IsNullOrWhiteSpace(playerUserId) ||
            stepNumber <= 0)
            return null;

        var owner = playerUserId.Trim();

        var pictures = await (
            from attempt in _db.GameAttempts.AsNoTracking()
            join progress in _db.GameAttemptProgress.AsNoTracking()
                on new { Id = attempt.Id, attempt.GameId, attempt.PlayerUserId }
                equals new { Id = progress.AttemptId, progress.GameId, progress.PlayerUserId }
            join game in _db.Games.AsNoTracking()
                on attempt.GameId equals game.Id
            join step in _db.GameSteps.AsNoTracking()
                on new { attempt.GameId, Step = progress.CurrentStepNumber }
                equals new { step.GameId, Step = step.StepNumber }
            join hint in _db.GameHints.AsNoTracking()
                on step.Id equals hint.GameStepId
            join picture in _db.GameCreatorPictures.AsNoTracking()
                on game.Id equals picture.GameId
            where attempt.Id == attemptId
                && attempt.GameId == gameId
                && attempt.PlayerUserId == owner
                && game.CreatorUserId != owner
                && game.Status == GameStatus.Published
                && !game.IsFlaggedForReview
                && game.SubmittedAtUtc != null
                && game.ApprovedAtUtc <= nowUtc
                && game.ExpiresAtUtc > nowUtc
                && game.DurationMinutes > 0
                && !_db.GameWinners.Any(w => w.GameId == game.Id)
                && attempt.StartedAtUtc <= nowUtc
                && attempt.DeadlineUtc > nowUtc
                && progress.CurrentStepNumber == stepNumber
                && progress.CurrentStepNumber <= progress.TotalSteps
                && (progress.Status == GameProgressStatus.InProgress ||
                    progress.Status == GameProgressStatus.WaitingForVerification)
                && picture.CreatorUserId == game.CreatorUserId
                && picture.StepNumber == stepNumber
                && hint.PhotoMediaId == picture.MediaId.ToString()
                && picture.VerificationStatus == 1
                && picture.VerifiedAtUtc != null
                && picture.RevokedAtUtc == null
            select new
            {
                attempt.PlayerUserId,
                ProgressOwner = progress.PlayerUserId,
                GameCreator = game.CreatorUserId,
                PictureCreator = picture.CreatorUserId,
                picture.ReservationId,
                picture.PrivateMediaReference
            })
            .Take(2)
            .ToArrayAsync(ct);

        if (pictures.Length != 1)
            return null;

        var result = pictures[0];

        if (!string.Equals(result.PlayerUserId, owner, StringComparison.Ordinal) ||
            !string.Equals(result.ProgressOwner, owner, StringComparison.Ordinal) ||
            !string.Equals(result.GameCreator, result.PictureCreator, StringComparison.Ordinal))
            return null;

        var expectedReference =
            $"cloudinary:authenticated:image:wayhunter/games/creator/{gameId:D}/{stepNumber}/{result.ReservationId:D}";

        return string.Equals(
            result.PrivateMediaReference,
            expectedReference,
            StringComparison.Ordinal)
                ? result.PrivateMediaReference
                : null;
    }

    public async Task<IReadOnlyList<MyGameDto>> GetMyGamesAsync(
        string creatorUserId,
        CancellationToken cancellationToken = default)
    {
        EnsureSqlServer();
        if (!Guid.TryParseExact(creatorUserId, "D", out var creatorId) || creatorId == Guid.Empty)
            return Array.Empty<MyGameDto>();
        return await _db.Games.AsNoTracking()
            .Where(game => game.CreatorUserId == creatorId.ToString("D"))
            .OrderByDescending(game => game.ApprovedAtUtc)
            .ThenBy(game => game.Id)
            .Select(game => new MyGameDto(
                game.Id, game.Title, game.Status, game.ApprovedAtUtc, game.ExpiresAtUtc, game.RejectionReason))
            .ToArrayAsync(cancellationToken);
    }

    private void EnsureSqlServerAndUtc(DateTimeOffset nowUtc)
    {
        EnsureSqlServer();
        if (nowUtc == default || nowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Valid UTC timestamp is required.", nameof(nowUtc));
    }

    private void EnsureSqlServer()
    {
        if (!_db.Database.IsSqlServer())
            throw new InvalidOperationException("Games read persistence requires SQL Server.");
    }
}
