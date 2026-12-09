using System.Data;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

// Server-only receipt. An API must construct this only after trusted provider verification.
public sealed record VerifiedCreatorPicture(string ProviderAssetIdHash, string PrivateMediaReference);

public sealed class SqlGameCreatorPictureStore(WayhunterSharedDbContext db)
{
    public async Task<GameCreatorPictureRow?> ReadAsync(Guid reservationId, string actor, CancellationToken ct) =>
        await db.GameCreatorPictures.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ReservationId == reservationId && x.CreatorUserId == actor, ct);

    public async Task<GameCreatorPictureRow> ReserveAsync(Guid gameId, int stepNumber, string actor,
        Guid reservationId, DateTimeOffset now, DateTimeOffset expires, CancellationToken ct)
    {
        if (gameId == Guid.Empty || stepNumber <= 0 || reservationId == Guid.Empty ||
            !Guid.TryParseExact(actor, "D", out var owner) || owner == Guid.Empty ||
            now.Offset != TimeSpan.Zero || expires.Offset != TimeSpan.Zero || expires <= now || expires > now.AddMinutes(15))
            throw new ArgumentException("Invalid picture reservation.");
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var game = await db.Games.FromSqlInterpolated($"SELECT * FROM dbo.Games WITH (UPDLOCK, HOLDLOCK) WHERE Id={gameId}").AsNoTracking().SingleOrDefaultAsync(ct);
            if (game is null || game.CreatorUserId != actor || game.Status != GameStatus.Draft ||
                !await db.GameSteps.AnyAsync(x => x.GameId == gameId && x.StepNumber == stepNumber, ct))
                throw new UnauthorizedAccessException("Draft stage is unavailable.");
            var existing = await db.GameCreatorPictures.SingleOrDefaultAsync(x => x.ReservationId == reservationId, ct);
            if (existing is not null)
            {
                if (existing.CreatorUserId != actor || existing.GameId != gameId || existing.StepNumber != stepNumber ||
                    existing.RevokedAtUtc != null || existing.VerificationStatus == 0 && existing.ExpiresAtUtc <= now)
                    throw new InvalidOperationException("Reservation is unavailable.");
                await tx.CommitAsync(ct);
                return existing;
            }
            var row = new GameCreatorPictureRow { MediaId = Guid.NewGuid(), CreatorUserId = actor,
                GameId = gameId, StepNumber = stepNumber, ReservationId = reservationId,
                CreatedAtUtc = now, ExpiresAtUtc = expires };
            db.GameCreatorPictures.Add(row);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return row;
        });
    }

    public async Task<GameCreatorPictureRow> BindVerifiedAsync(Guid reservationId, string actor,
        VerifiedCreatorPicture receipt, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (reservationId == Guid.Empty || now.Offset != TimeSpan.Zero ||
            receipt.ProviderAssetIdHash.Length != 64 || !receipt.ProviderAssetIdHash.All(Uri.IsHexDigit) ||
            !receipt.PrivateMediaReference.StartsWith("cloudinary:authenticated:image:", StringComparison.Ordinal) ||
            receipt.PrivateMediaReference.Length > 2048) throw new ArgumentException("Invalid verified provider receipt.");
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var row = await db.GameCreatorPictures.SingleOrDefaultAsync(x => x.ReservationId == reservationId && x.CreatorUserId == actor, ct)
                ?? throw new UnauthorizedAccessException("Reservation is unavailable.");
            var game = await db.Games.FromSqlInterpolated($"SELECT * FROM dbo.Games WITH (UPDLOCK, HOLDLOCK) WHERE Id={row.GameId}").AsNoTracking().SingleOrDefaultAsync(ct);
            if (game is null || game.CreatorUserId != actor || game.Status != GameStatus.Draft || row.RevokedAtUtc != null ||
                !await db.GameSteps.AnyAsync(x => x.GameId == row.GameId && x.StepNumber == row.StepNumber, ct))
                throw new UnauthorizedAccessException("Draft stage is unavailable.");
            var expectedReference =
                $"cloudinary:authenticated:image:wayhunter/games/creator/{row.GameId:D}/{row.StepNumber}/{row.ReservationId:D}";

            if (!string.Equals(
                receipt.PrivateMediaReference,
                expectedReference,
                StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Provider asset does not match the picture reservation.");
            }

            if (row.VerificationStatus == 1)
            {
                if (row.ProviderAssetIdHash != receipt.ProviderAssetIdHash || row.PrivateMediaReference != receipt.PrivateMediaReference)
                    throw new InvalidOperationException("Reservation already bound.");
                await tx.CommitAsync(ct);
                return row;
            }
            if (row.ExpiresAtUtc <= now || now < row.CreatedAtUtc) throw new InvalidOperationException("Reservation expired.");
            if (await db.GameCreatorPictures.AnyAsync(x => x.ProviderAssetIdHash == receipt.ProviderAssetIdHash, ct))
                throw new InvalidOperationException("Provider asset already bound.");
            row.ProviderAssetIdHash = receipt.ProviderAssetIdHash;
            row.PrivateMediaReference = receipt.PrivateMediaReference;
            row.VerificationStatus = 1;
            row.VerifiedAtUtc = now;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return row;
        });
    }
}
