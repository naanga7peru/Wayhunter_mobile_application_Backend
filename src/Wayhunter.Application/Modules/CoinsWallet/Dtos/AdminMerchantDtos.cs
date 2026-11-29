using System.ComponentModel.DataAnnotations;

namespace Wayhunter.Application.Modules.CoinsWallet.Dtos;

public sealed record SaveAdminMerchantRequest([Required, StringLength(160)] string Name);

public sealed record VerifyAdminMerchantRecordRequest([Required, StringLength(1000)] string Reason);

public sealed record CreateMerchantVoucherOfferRequest(
    [Required, StringLength(100)] string OfferCode,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc);

public sealed record AdminMerchantDto(
    Guid MerchantId,
    string Name,
    string CreatedByAdminUserId,
    DateTimeOffset CreatedAtUtc,
    string UpdatedByAdminUserId,
    DateTimeOffset UpdatedAtUtc,
    string? VerifiedByAdminUserId,
    DateTimeOffset? VerifiedAtUtc,
    string? VerificationReason);

public sealed record AdminMerchantOfferDto(
    Guid MerchantId,
    Guid OfferId,
    string OfferCode,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    bool IsActive,
    int AvailableStock,
    string CreatedByAdminUserId,
    DateTimeOffset CreatedAtUtc,
    string? VerifiedByAdminUserId,
    DateTimeOffset? VerifiedAtUtc,
    string? VerificationReason);

public sealed record AdminMerchantPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
