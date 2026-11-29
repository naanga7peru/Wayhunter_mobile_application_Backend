using Wayhunter.Application.Modules.CoinsWallet.Dtos;

namespace Wayhunter.Application.Modules.CoinsWallet.Interfaces;

public interface IAdminVoucherStockReader
{
    Task<AdminVoucherStockPage> ReadAsync(
        int page, int pageSize, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default);
}
