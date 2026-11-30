using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace Identity.Base.Features.Authentication;

internal sealed class AccountBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var result = await Context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Principal is null)
        {
            return result;
        }

        return result.Principal.HasScope("identity.api") && result.Principal.HasAudience("identity.api")
            && result.Principal.GetClaim("identity.principal_type") != "ServicePrincipal"
            && Guid.TryParse(result.Principal.GetClaim(OpenIddictConstants.Claims.Subject), out _)
            ? result
            : AuthenticateResult.Fail("The access token is not authorized for the account API.");
    }
}
