using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.CoinsWallet.Interfaces;

namespace Wayhunter.Api.Controllers.Admin.CoinsWallet;

[ApiController]
[Authorize(Policy = CoinsWalletAdministratorPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin/coins-wallet/vouchers/stock")]
public sealed class AdminVoucherStockController(TimeProvider clock, IAdminVoucherStockReader? reader = null)
    : ControllerBase
{
    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.VoucherStock)]
    [ProducesResponseType<AdminVoucherStockPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AdminVoucherStockPage>> Read(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
        {
            return BadRequest(ApiErrorResponse.Create(
                "invalid_voucher_stock_page", "Page or page size is out of range.", HttpContext.TraceIdentifier));
        }

        if (reader is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiErrorResponse.Create(
                "voucher_stock_unavailable", "Voucher stock is unavailable.", HttpContext.TraceIdentifier));
        }

        return Ok(await reader.ReadAsync(page, pageSize, clock.GetUtcNow(), cancellationToken));
    }
}
