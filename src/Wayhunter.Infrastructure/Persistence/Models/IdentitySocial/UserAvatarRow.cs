namespace Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

public sealed class UserAvatarRow
{
    public string UserId { get; init; } = string.Empty;
    public byte[] Png { get; set; } = [];
}
