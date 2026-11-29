using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;

namespace Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;

public static class SampleVoucherStockQueries
{
    public static IQueryable<SampleVoucherInventoryRow> AvailableAt(
        this IQueryable<SampleVoucherInventoryRow> inventory,
        DateTimeOffset nowUtc) =>
        inventory.Where(item => item.AssignedRequestId == null && item.ExpiresAtUtc > nowUtc);
}
