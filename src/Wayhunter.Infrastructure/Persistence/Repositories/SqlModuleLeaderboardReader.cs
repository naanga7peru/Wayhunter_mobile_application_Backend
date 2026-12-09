using Microsoft.EntityFrameworkCore;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories;

/// <summary>Ranks approved activity over the existing review records.</summary>
public sealed class SqlModuleLeaderboardReader(WayhunterSharedDbContext db)
{
    public enum Activity { Hunter, Game }

    public sealed record Entry(string UserId, string DisplayName, int Position, int Score);

    public async Task<IReadOnlyList<Entry>> ReadAdminGameLeaderboardAsync(
        CancellationToken cancellationToken)
    {
        var participants =
            from winner in db.GameWinners.AsNoTracking()
            join progress in db.GameAttemptProgress.AsNoTracking()
                on new
                {
                    winner.GameId,
                    winner.AttemptId,
                    winner.PlayerUserId
                }
                equals new
                {
                    progress.GameId,
                    progress.AttemptId,
                    progress.PlayerUserId
                }
            where progress.Status == GameProgressStatus.Completed &&
                db.GameResultDecisions.Any(decision =>
                    decision.GameId == winner.GameId &&
                    decision.AttemptId == winner.AttemptId &&
                    decision.IsApproved)
            select winner.PlayerUserId;

        var rows = await (
            from account in db.Users.AsNoTracking()
            where account.Status == UserAccountStatus.Active &&
                account.VerifiedAtUtc != null &&
                account.DeletionRequestedAtUtc == null
            join participant in participants
                on account.UserId equals participant
            group participant by new
            {
                account.UserId,
                account.DisplayName
            }
            into player
            select new
            {
                player.Key.UserId,
                player.Key.DisplayName,
                Score = player.Count()
            })
            .OrderByDescending(row => row.Score)
            .ThenBy(row => row.UserId)
            .Take(50)
            .ToListAsync(cancellationToken);

        return rows.Select((row, index) =>
            new Entry(
                row.UserId,
                row.DisplayName,
                index + 1,
                row.Score))
            .ToArray();
    }

    public async Task<IReadOnlyList<Entry>> ReadAsync(
        Activity activity, string viewerId, CancellationToken cancellationToken)
    {
        var participants = activity switch
        {
            Activity.Hunter => db.HunterSubmissions
                .Where(submission => submission.Status == HunterSubmissionStatus.Approved &&
                    db.HunterReviewDecisions.Any(decision =>
                        decision.HunterSubmissionId == submission.Id &&
                        decision.ResultingStatus == HunterSubmissionStatus.Approved))
                .Select(submission => submission.UserId),
            Activity.Game =>
                from winner in db.GameWinners
                join progress in db.GameAttemptProgress
                    on new { winner.GameId, winner.AttemptId, winner.PlayerUserId }
                    equals new { progress.GameId, progress.AttemptId, progress.PlayerUserId }
                where progress.Status == GameProgressStatus.Completed &&
                    db.GameResultDecisions.Any(decision =>
                        decision.GameId == winner.GameId &&
                        decision.AttemptId == winner.AttemptId && decision.IsApproved)
                select winner.PlayerUserId,
            _ => throw new ArgumentOutOfRangeException(nameof(activity)),
        };

        var rows = await (
            from account in db.Users.AsNoTracking()
            where account.Status == UserAccountStatus.Active &&
                account.VerifiedAtUtc != null && account.DeletionRequestedAtUtc == null &&
                !db.BlockedUserRelationships.Any(block =>
                    (block.BlockerUserId == viewerId && block.BlockedUserId == account.UserId) ||
                    (block.BlockedUserId == viewerId && block.BlockerUserId == account.UserId))
            join participant in participants on account.UserId equals participant
            group participant by new { account.UserId, account.DisplayName } into player
            select new { player.Key.UserId, player.Key.DisplayName, Score = player.Count() })
            .OrderByDescending(row => row.Score)
            .ThenBy(row => row.UserId)
            .Take(50)
            .ToListAsync(cancellationToken);

        return rows.Select((row, index) =>
            new Entry(row.UserId, row.DisplayName, index + 1, row.Score)).ToArray();
    }
}
