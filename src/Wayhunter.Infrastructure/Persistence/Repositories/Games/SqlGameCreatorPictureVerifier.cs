using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.Games;

/// <summary>Checks a server-verified creator picture against its complete draft scope.</summary>
public sealed class SqlGameCreatorPictureVerifier(WayhunterSharedDbContext db) : IGameClueMediaAccessVerifier
{
    public async Task<bool> IsUsableCreatorClueMediaAsync(GameCreatorClueMediaScope scope,
        CancellationToken cancellationToken = default)
    {
        if (scope is null || !Guid.TryParse(scope.MediaId, out var mediaId) || mediaId == Guid.Empty ||
            !Guid.TryParse(scope.CreatorUserId, out var creatorId) || creatorId == Guid.Empty ||
            scope.GameId == Guid.Empty || scope.StepNumber <= 0 || !db.Database.IsSqlServer()) return false;

        var connection = db.Database.GetDbConnection();
        var close = connection.State != ConnectionState.Open;
        if (close) await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                SELECT CASE WHEN OBJECT_ID(N'dbo.GameCreatorPictures', N'U') IS NULL THEN 0 ELSE 1 END
                """;
            if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) != 1) return false;
            command.CommandText = """
                SELECT COUNT_BIG(*) FROM dbo.GameCreatorPictures p
                INNER JOIN dbo.Games g ON g.Id=p.GameId
                INNER JOIN dbo.GameSteps s ON s.GameId=p.GameId AND s.StepNumber=p.StepNumber
                WHERE p.MediaId=@media AND p.CreatorUserId=@creator AND p.GameId=@game
                  AND p.StepNumber=@step AND p.VerificationStatus=1
                  AND p.VerifiedAtUtc IS NOT NULL AND p.RevokedAtUtc IS NULL
                  AND g.CreatorUserId=@creator AND g.Status=4
                """;
            void Add(string name, object value) { var p = command.CreateParameter(); p.ParameterName = name; p.Value = value; command.Parameters.Add(p); }
            Add("@media", mediaId); Add("@creator", creatorId.ToString("D"));
            Add("@game", scope.GameId); Add("@step", scope.StepNumber);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) == 1;
        }
        finally { if (close) await db.Database.CloseConnectionAsync(); }
    }
}
