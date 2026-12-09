using System.Net.Http.Headers;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.Games.Interfaces;

namespace Wayhunter.Api.Services.Games;

public sealed class CurrentAdminGameProofDecisionAuthorizer(
    IHttpContextAccessor accessor,
    TrustedAdministratorRoleResolutionService roles) : IGameStageProofDecisionAuthorizer
{
    public async Task<bool> IsAuthorizedAsync(string authenticatedReviewerUserId, Guid gameId,
        CancellationToken cancellationToken = default)
    {
        var http = accessor.HttpContext;
        if (http is null || !TrustedIdentityAccessContract.TryResolveUserId(http.User, out var principalId) ||
            !string.Equals(principalId, authenticatedReviewerUserId, StringComparison.Ordinal)) return false;
        if (http.User.Identity?.AuthenticationType == "WayhunterAdminBrowser")
            return http.User.IsInRole("Admin");

        var header = http.Request.Headers.Authorization;
        if (header.Count != 1 || !AuthenticationHeaderValue.TryParse(header, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(bearer.Parameter)) return false;
        var role = await roles.ResolveAdminRoleClaimAsync(bearer.Parameter, cancellationToken);
        return role is { Value: "Admin" };
    }
}
