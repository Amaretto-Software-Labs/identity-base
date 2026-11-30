using OpenIddict.Abstractions;

namespace Identity.Base.Features.Authentication.Authorize;

/// <summary>
/// A host may set this HTTP feature after verifying the user's interactive approval for the current
/// authorization request. It applies to this request only and does not create a reusable grant.
/// </summary>
public sealed record VerifiedClientConsent(string Subject, string ClientId, string RedirectUri,
    IReadOnlyCollection<string> Scopes, IReadOnlyCollection<string> Resources)
{
    internal bool Covers(string subject, OpenIddictRequest request) =>
        Subject == subject && ClientId == request.ClientId && RedirectUri == request.RedirectUri
        && request.GetScopes().ToHashSet(StringComparer.Ordinal).SetEquals(Scopes)
        && request.GetResources().ToHashSet(StringComparer.Ordinal).SetEquals(Resources);
}
