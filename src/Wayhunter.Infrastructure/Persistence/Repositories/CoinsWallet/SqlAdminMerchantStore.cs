using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.CoinsWallet.Interfaces;
using Wayhunter.Domain.Modules.CoinsWallet.Rules;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;

namespace Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;

public sealed class SqlAdminMerchantStore(WayhunterSharedDbContext db) : IAdminMerchantStore
{
    public async Task<AdminMerchantPage<AdminMerchantDto>> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        var merchants = db.AdminMerchants.AsNoTracking();
        var total = await merchants.CountAsync(ct);
        var rows = await merchants.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(checked((page - 1) * pageSize)).Take(pageSize).ToListAsync(ct);
        return new(rows.Select(MapMerchant).ToArray(), page, pageSize, total);
    }

    public async Task<AdminMerchantDto> SaveAsync(Guid? merchantId, string name, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var merchant = merchantId is { } id
            ? await GetMerchantAsync(id, ct)
            : new AdminMerchantRow { Id = Guid.NewGuid(), CreatedAtUtc = now, CreatedByAdminUserId = actor };
        merchant.Name = name;
        merchant.UpdatedAtUtc = now;
        merchant.UpdatedByAdminUserId = actor;
        if (merchantId is null)
            db.AdminMerchants.Add(merchant);

        await SaveChangesAsync(ct);
        return MapMerchant(merchant);
    }

    public async Task<AdminMerchantDto> VerifyAsync(Guid merchantId, string reason, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var merchant = await GetMerchantAsync(merchantId, ct);
        if (merchant.VerifiedAtUtc is null)
        {
            merchant.VerifiedAtUtc = now;
            merchant.VerifiedByAdminUserId = actor;
            merchant.VerificationReason = reason;
            await SaveChangesAsync(ct);
        }
        return MapMerchant(merchant);
    }

    public async Task<AdminMerchantPage<AdminMerchantOfferDto>> ListOffersAsync(
        Guid merchantId, int page, int pageSize, DateTimeOffset now, CancellationToken ct)
    {
        if (!await db.AdminMerchants.AnyAsync(x => x.Id == merchantId, ct))
            throw new KeyNotFoundException("Merchant was not found.");

        var offers = db.AdminMerchantVoucherOffers.AsNoTracking().Where(x => x.MerchantId == merchantId);
        var available = db.SampleVoucherInventory.AvailableAt(now);
        var total = await offers.CountAsync(ct);
        var rows = await offers.OrderBy(x => x.Offer.OfferCode).ThenBy(x => x.OfferId)
            .Skip(checked((page - 1) * pageSize)).Take(pageSize)
            .Select(x => new AdminMerchantOfferDto(
                x.MerchantId, x.OfferId, x.Offer.OfferCode, x.Offer.ValidFromUtc, x.Offer.ValidUntilUtc,
                x.Offer.IsActive, available.Count(item => item.OfferId == x.OfferId),
                x.CreatedByAdminUserId, x.CreatedAtUtc, x.VerifiedByAdminUserId, x.VerifiedAtUtc,
                x.VerificationReason))
            .ToArrayAsync(ct);
        return new(rows, page, pageSize, total);
    }

    public async Task<AdminMerchantOfferDto> CreateOfferAsync(
        Guid merchantId, CreateMerchantVoucherOfferRequest request, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var merchant = await GetMerchantAsync(merchantId, ct);
        if (merchant.VerifiedAtUtc is null)
            throw new InvalidOperationException("Verify the merchant before creating an offer.");
        var code = request.OfferCode.Trim();
        if (request.ValidFromUtc == default || request.ValidUntilUtc <= request.ValidFromUtc || request.ValidUntilUtc <= now)
            throw new ArgumentException("The offer validity window must end after its start and the current time.");
        if (await db.SampleVoucherOffers.AnyAsync(x => x.OfferCode == code, ct))
            throw new InvalidOperationException("The offer code is already in use.");

        var link = new AdminMerchantVoucherOfferRow
        {
            MerchantId = merchantId,
            OfferId = Guid.NewGuid(),
            CreatedByAdminUserId = actor,
            CreatedAtUtc = now,
        };
        link.Offer = new SampleVoucherOfferRow
        {
            Id = link.OfferId,
            OfferCode = code,
            CostCoins = SampleVoucherPolicy.VoucherCostCoins,
            ReferenceValueLkr = SampleVoucherPolicy.ReferenceValueLkr,
            ValidFromUtc = request.ValidFromUtc.ToUniversalTime(),
            ValidUntilUtc = request.ValidUntilUtc.ToUniversalTime(),
            IsActive = false,
        };
        db.AdminMerchantVoucherOffers.Add(link);
        await SaveChangesAsync(ct);
        return MapOffer(link, 0);
    }

    public async Task<AdminMerchantOfferDto> VerifyOfferAsync(
        Guid merchantId, Guid offerId, string reason, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var link = await db.AdminMerchantVoucherOffers.Include(x => x.Offer)
            .SingleOrDefaultAsync(x => x.MerchantId == merchantId && x.OfferId == offerId, ct)
            ?? throw new KeyNotFoundException("Offer was not found for this merchant.");
        var stock = await db.SampleVoucherInventory.AvailableAt(now).CountAsync(x => x.OfferId == offerId, ct);
        if (link.VerifiedAtUtc is null)
        {
            if (link.Offer.ValidUntilUtc <= now || stock == 0)
                throw new InvalidOperationException("The offer must be unexpired and have available stock to be verified.");
            link.VerifiedAtUtc = now;
            link.VerifiedByAdminUserId = actor;
            link.VerificationReason = reason;
            link.Offer.IsActive = true;
            await SaveChangesAsync(ct);
        }
        return MapOffer(link, stock);
    }

    private async Task<AdminMerchantRow> GetMerchantAsync(Guid id, CancellationToken ct) =>
        await db.AdminMerchants.SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new KeyNotFoundException("Merchant was not found.");

    private async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new InvalidOperationException("The record changed. Refresh it and retry.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new InvalidOperationException("The offer code is already in use.");
        }
    }

    private static AdminMerchantDto MapMerchant(AdminMerchantRow x) => new(
        x.Id, x.Name, x.CreatedByAdminUserId, x.CreatedAtUtc, x.UpdatedByAdminUserId, x.UpdatedAtUtc,
        x.VerifiedByAdminUserId, x.VerifiedAtUtc, x.VerificationReason);

    private static AdminMerchantOfferDto MapOffer(AdminMerchantVoucherOfferRow x, int stock) => new(
        x.MerchantId, x.OfferId, x.Offer.OfferCode, x.Offer.ValidFromUtc, x.Offer.ValidUntilUtc,
        x.Offer.IsActive, stock, x.CreatedByAdminUserId, x.CreatedAtUtc,
        x.VerifiedByAdminUserId, x.VerifiedAtUtc, x.VerificationReason);
}
