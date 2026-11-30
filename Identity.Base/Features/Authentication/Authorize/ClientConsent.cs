using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreConstants;

namespace Identity.Base.Features.Authentication.Authorize;

internal static class ClientConsent
{
    private const string Ticket = "identity_consent_ticket";
    private const string Decision = "identity_consent_decision";

    public static async Task<IResult?> CheckAsync(HttpContext context, OpenIddictRequest request,
        ClaimsPrincipal principal, string subject, IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations, IDataProtectionProvider protection, CancellationToken token)
    {
        var application = await applications.FindByClientIdAsync(request.ClientId!, token);
        if (application is null)
        {
            return Deny(Errors.InvalidClient);
        }

        var client = (await applications.GetIdAsync(application, token))!;
        var consent = await applications.GetConsentTypeAsync(application, token);
        object? grant = null;
        await foreach (var existing in authorizations.FindAsync(subject, client, Statuses.Valid,
            AuthorizationTypes.Permanent, request.GetScopes(), token))
        {
            grant = existing;
            break;
        }

        if (consent == ConsentTypes.External && grant is null)
        {
            return Deny(Errors.ConsentRequired);
        }

        var needsApproval = request.HasPromptValue(PromptValues.Consent) || consent == ConsentTypes.Systematic
            || (grant is null && consent != ConsentTypes.Implicit);
        var hostApproved = consent is ConsentTypes.Explicit or ConsentTypes.Systematic
            && context.Features.Get<VerifiedClientConsent>()?.Covers(subject, request) == true;
        // A decision submitted from an outstanding prompt takes precedence over a grant created in another tab.
        var decision = (string?)request.GetParameter(Decision);
        if (decision is not null || (needsApproval && !hostApproved))
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Deny(Errors.ConsentRequired);
            }

            var parameters = request.GetParameters().Where(pair => pair.Key is not Ticket and not Decision)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value.ToString() ?? string.Empty);
            var binding = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { subject, parameters })));
            var protector = protection.CreateProtector("Identity.Base.OAuthConsent.v1").ToTimeLimitedDataProtector();
            if (decision is null)
            {
                return Render(context, request, parameters, protector.Protect(binding, TimeSpan.FromMinutes(5)));
            }

            if (!HttpMethods.IsPost(context.Request.Method))
            {
                return Deny(Errors.AccessDenied);
            }

            try
            {
                var ticket = (string?)request.GetParameter(Ticket);
                if (string.IsNullOrEmpty(ticket) || protector.Unprotect(ticket) != binding)
                {
                    return Deny(Errors.AccessDenied);
                }
            }
            catch (CryptographicException)
            {
                return Deny(Errors.AccessDenied);
            }

            if (decision != "allow")
            {
                return Deny(Errors.AccessDenied);
            }

            grant ??= await authorizations.CreateAsync(principal, subject, client, AuthorizationTypes.Permanent,
                request.GetScopes(), token);
        }

        if (grant is not null)
        {
            principal.SetAuthorizationId(await authorizations.GetIdAsync(grant, token));
        }

        return null;
    }

    private static IResult Render(HttpContext context, OpenIddictRequest request, Dictionary<string, string> parameters, string ticket)
    {
        context.Response.Headers.CacheControl = "no-store";
        // Browsers apply form-action to the authorization response redirect as well as the form POST.
        var validation = context.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction
            ?.GetProperty<ValidateAuthorizationRequestContext>(typeof(ValidateAuthorizationRequestContext).FullName!);
        var formAction = "'self'";
        if (Uri.TryCreate(validation?.RedirectUri, UriKind.Absolute, out var callback))
        {
            var destination = callback.Host.Length == 0 ? callback.Scheme + ":" :
                callback.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            formAction += " " + destination;
        }
        context.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; frame-ancestors 'none'; form-action {formAction}; base-uri 'none'";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        var html = new StringBuilder("<!doctype html><html lang='en'><meta charset='utf-8'><title>Authorize application</title><h1>Authorize application</h1><p>");
        html.Append(WebUtility.HtmlEncode(request.ClientId)).Append(" requests access to the following scopes.</p><ul>");
        foreach (var scope in request.GetScopes())
        {
            html.Append("<li>").Append(WebUtility.HtmlEncode(scope)).Append("</li>");
        }

        html.Append("</ul><form method='post' action='").Append(WebUtility.HtmlEncode(context.Request.PathBase + context.Request.Path)).Append("'>");
        parameters[Ticket] = ticket;
        foreach (var (name, value) in parameters)
        {
            html.Append("<input type='hidden' name='").Append(WebUtility.HtmlEncode(name)).Append("' value='")
                .Append(WebUtility.HtmlEncode(value)).Append("'>");
        }

        html.Append("<button name='").Append(Decision).Append("' value='allow'>Allow access</button> ")
            .Append("<button name='").Append(Decision).Append("' value='deny'>Deny access</button></form></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static IResult Deny(string error) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?> { [OpenIddictServerAspNetCoreConstants.Properties.Error] = error }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
