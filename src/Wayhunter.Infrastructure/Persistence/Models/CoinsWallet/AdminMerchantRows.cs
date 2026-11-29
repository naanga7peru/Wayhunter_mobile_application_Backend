namespace Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;

public sealed class AdminMerchantRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CreatedByAdminUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string UpdatedByAdminUserId { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string? VerifiedByAdminUserId { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public string? VerificationReason { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class AdminMerchantVoucherOfferRow
{
    public Guid OfferId { get; set; }
    public Guid MerchantId { get; set; }
    public SampleVoucherOfferRow Offer { get; set; } = null!;
    public string CreatedByAdminUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? VerifiedByAdminUserId { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public string? VerificationReason { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
