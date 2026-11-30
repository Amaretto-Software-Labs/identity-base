using System.Security.Claims;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Identity.Base.OpenIddict;

internal static class OpenIddictClaimDestinations
{
    internal static IEnumerable<string> GetDestinations(Claim claim)
    {
        if (claim.Type is "AspNet.Identity.SecurityStamp" or ClaimTypes.Name)
        {
            yield break;
        }

        var email = claim.Type is Claims.Email or Claims.EmailVerified or ClaimTypes.Email;
        var profile = claim.Type is Claims.Name || claim.Type.StartsWith("metadata:", StringComparison.OrdinalIgnoreCase);
        if ((email && claim.Subject?.HasScope(Scopes.Email) != true)
            || (profile && claim.Subject?.HasScope(Scopes.Profile) != true))
        {
            yield break;
        }

        yield return Destinations.AccessToken;
        if (claim.Type is Claims.Subject or Claims.Email or Claims.EmailVerified or Claims.Name)
        {
            yield return Destinations.IdentityToken;
        }
    }
}
