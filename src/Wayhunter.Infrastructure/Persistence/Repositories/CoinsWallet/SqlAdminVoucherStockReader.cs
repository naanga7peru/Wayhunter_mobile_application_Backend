using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.CoinsWallet.Interfaces;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;

public sealed class SqlAdminVoucherStockReader(WayhunterSharedDbContext db) : IAdminVoucherStockReader
{
    public async Task<AdminVoucherStockPage> ReadAsync(
        int page, int pageSize, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        var offers = db.SampleVoucherOffers.AsNoTracking();
        var available = db.SampleVoucherInventory.AvailableAt(nowUtc);
        var totalCount = await offers.CountAsync(cancellationToken);
        var items = await offers.OrderBy(offer => offer.OfferCode)
            .ThenBy(offer => offer.Id)
            .Skip(checked((page - 1) * pageSize))
            .Take(pageSize)
            .Select(offer => new AdminVoucherStockItem(
                offer.Id,
                offer.OfferCode,
                offer.CostCoins,
                offer.ReferenceValueLkr,
                offer.IsActive,
                offer.ValidFromUtc,
                offer.ValidUntilUtc,
                available.Count(item => item.OfferId == offer.Id)))
            .ToArrayAsync(cancellationToken);
        return new AdminVoucherStockPage(items, page, pageSize, totalCount);
    }
}
