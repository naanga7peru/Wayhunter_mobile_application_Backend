namespace Wayhunter.Infrastructure.Persistence.Models.Games;

public sealed class GameCreatorPictureRow
{
    public Guid MediaId { get; set; }
    public string CreatorUserId { get; set; } = string.Empty;
    public Guid GameId { get; set; }
    public int StepNumber { get; set; }
    public Guid ReservationId { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public string? ProviderAssetIdHash { get; set; }
    public string? PrivateMediaReference { get; set; }
    public int VerificationStatus { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}
