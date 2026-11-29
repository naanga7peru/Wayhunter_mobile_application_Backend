using Wayhunter.Application.Modules.CoinsWallet.Dtos;

namespace Wayhunter.Application.Modules.CoinsWallet.Interfaces;

public interface IAdminMerchantStore
{
    Task<AdminMerchantPage<AdminMerchantDto>> ListAsync(int page, int pageSize, CancellationToken ct);
    Task<AdminMerchantDto> SaveAsync(Guid? merchantId, string name, string actor, DateTimeOffset now, CancellationToken ct);
    Task<AdminMerchantDto> VerifyAsync(Guid merchantId, string reason, string actor, DateTimeOffset now, CancellationToken ct);
    Task<AdminMerchantPage<AdminMerchantOfferDto>> ListOffersAsync(Guid merchantId, int page, int pageSize, DateTimeOffset now, CancellationToken ct);
    Task<AdminMerchantOfferDto> CreateOfferAsync(Guid merchantId, CreateMerchantVoucherOfferRequest request, string actor, DateTimeOffset now, CancellationToken ct);
    Task<AdminMerchantOfferDto> VerifyOfferAsync(Guid merchantId, Guid offerId, string reason, string actor, DateTimeOffset now, CancellationToken ct);
}
