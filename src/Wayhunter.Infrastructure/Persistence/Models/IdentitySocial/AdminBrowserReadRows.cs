namespace Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

public sealed class AdminBrowserReadGrant
{
    public required string UserId { get; init; }
    public required string Permission { get; init; }
    public required string ResourceType { get; init; }
    public Guid ResourceId { get; init; }
    public DateTimeOffset GrantedAtUtc { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; init; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}

public sealed class AdminBrowserVoucherStockRead
{
    public Guid Id { get; init; }
    public required string UserId { get; init; }
    public Guid OfferId { get; init; }
    public DateTimeOffset ReadAtUtc { get; init; }
}
