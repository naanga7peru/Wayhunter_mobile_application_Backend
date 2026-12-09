namespace Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

public sealed class UserModerationAuditRow
{
    public Guid Id { get; init; }
    public required string ActorUserId { get; init; }
    public required string TargetUserId { get; init; }
    public required string Action { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
}
