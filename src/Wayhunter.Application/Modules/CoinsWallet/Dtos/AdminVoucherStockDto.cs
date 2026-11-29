namespace Wayhunter.Application.Modules.CoinsWallet.Dtos;

public sealed record AdminVoucherStockItem(
    Guid OfferId,
    string OfferCode,
    long CostCoins,
    decimal ReferenceValueLkr,
    bool IsActive,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    int AvailableStock);

public sealed record AdminVoucherStockPage(
    IReadOnlyList<AdminVoucherStockItem> Items,
    int Page,
    int PageSize,
    int TotalCount);
