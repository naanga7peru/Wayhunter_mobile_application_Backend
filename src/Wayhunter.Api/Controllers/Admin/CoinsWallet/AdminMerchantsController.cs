using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.CoinsWallet.Interfaces;

namespace Wayhunter.Api.Controllers.Admin.CoinsWallet;

[ApiController]
[Authorize(Policy = CoinsWalletAdministratorPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin/coins-wallet/merchants")]
public sealed class AdminMerchantsController(TimeProvider clock, IAdminMerchantStore? store = null)
    : ControllerBase
{
    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.Merchants)]
    [ProducesResponseType<AdminMerchantPage<AdminMerchantDto>>(StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Execute((source, _) =>
        {
            ValidatePage(page, pageSize);
            return source.ListAsync(page, pageSize, ct);
        });

    [HttpPost]
    [ProducesResponseType<AdminMerchantDto>(StatusCodes.Status201Created)]
    public Task<IActionResult> Create(SaveAdminMerchantRequest request, CancellationToken ct) =>
        Execute((source, actor) => source.SaveAsync(null, request.Name.Trim(), actor, clock.GetUtcNow(), ct),
            StatusCodes.Status201Created);

    [HttpPut("{merchantId:guid}")]
    [ProducesResponseType<AdminMerchantDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Edit(Guid merchantId, SaveAdminMerchantRequest request, CancellationToken ct) =>
        Execute((source, actor) => source.SaveAsync(merchantId, request.Name.Trim(), actor, clock.GetUtcNow(), ct));

    [HttpPost("{merchantId:guid}/verify")]
    [ProducesResponseType<AdminMerchantDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Verify(Guid merchantId, VerifyAdminMerchantRecordRequest request, CancellationToken ct) =>
        Execute((source, actor) => source.VerifyAsync(merchantId, request.Reason.Trim(), actor, clock.GetUtcNow(), ct));

    [HttpGet("{merchantId:guid}/offers")]
    [AdminBrowserReadAttribute(AdminBrowserRead.MerchantOffers)]
    [ProducesResponseType<AdminMerchantPage<AdminMerchantOfferDto>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListOffers(Guid merchantId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Execute((source, _) =>
        {
            ValidatePage(page, pageSize);
            return source.ListOffersAsync(merchantId, page, pageSize, clock.GetUtcNow(), ct);
        });

    [HttpPost("{merchantId:guid}/offers")]
    [ProducesResponseType<AdminMerchantOfferDto>(StatusCodes.Status201Created)]
    public Task<IActionResult> CreateOffer(Guid merchantId, CreateMerchantVoucherOfferRequest request, CancellationToken ct) =>
        Execute((source, actor) => source.CreateOfferAsync(merchantId, request, actor, clock.GetUtcNow(), ct),
            StatusCodes.Status201Created);

    [HttpPost("{merchantId:guid}/offers/{offerId:guid}/verify")]
    [ProducesResponseType<AdminMerchantOfferDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> VerifyOffer(Guid merchantId, Guid offerId, VerifyAdminMerchantRecordRequest request, CancellationToken ct) =>
        Execute((source, actor) => source.VerifyOfferAsync(merchantId, offerId, request.Reason.Trim(), actor, clock.GetUtcNow(), ct));

    private async Task<IActionResult> Execute<T>(
        Func<IAdminMerchantStore, string, Task<T>> action, int status = StatusCodes.Status200OK)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor))
            return Unauthorized();
        if (store is null)
            return Error(StatusCodes.Status503ServiceUnavailable,
                "merchant_management_unavailable", "Merchant management is unavailable.");

        try
        {
            return StatusCode(status, await action(store, actor));
        }
        catch (ArgumentException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_merchant_request", ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return Error(StatusCodes.Status404NotFound, "merchant_record_not_found", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Error(StatusCodes.Status409Conflict, "merchant_state_conflict", ex.Message);
        }
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, ApiErrorResponse.Create(code, message, HttpContext.TraceIdentifier));

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
            throw new ArgumentException("Page or page size is out of range.");
    }
}
