using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Validation.AspNetCore;

namespace Identity.Base.Features.Authentication;

public static class IdentityBaseAuthenticationSchemes
{
    internal const string AccountBearer = "Identity.Base.AccountBearer";
    public const string Account = "Identity.Base.Account";

    internal static string SelectAccountScheme(HttpContext context)
        => context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? AccountBearer
                : IdentityConstants.ApplicationScheme;
}
