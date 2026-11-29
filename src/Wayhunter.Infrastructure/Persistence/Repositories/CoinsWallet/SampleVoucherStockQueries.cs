using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;

namespace Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;

internal static class SampleVoucherStockQueries
{
    internal static IQueryable<SampleVoucherInventoryRow> AvailableAt(
        this IQueryable<SampleVoucherInventoryRow> inventory,
        DateTimeOffset nowUtc) =>
        inventory.Where(item => item.AssignedRequestId == null && item.ExpiresAtUtc > nowUtc);
}
