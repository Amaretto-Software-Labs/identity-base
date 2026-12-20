using System.Text.Json;
using Identity.Base.Features.Authentication.Login;
using Identity.Base.Features.Security;
using Identity.Base.Identity;
using Identity.Base.Logging;
using Identity.Base.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Identity.Base.Features.Authentication.Passkeys;

internal static class PasskeyEndpoints
{
    internal static void MapPasskeys(this IEndpointRouteBuilder endpoints)
    {
        var settings = endpoints.ServiceProvider.GetRequiredService<IOptions<PasskeyOptions>>().Value;
        var group = endpoints.MapGroup("/auth/passkeys").WithTags("Passkeys")
            .AddEndpointFilter(PasskeySession.RequireBrowserAsync);
        group.MapGet("/configuration", () => Results.Ok(new { settings.Enabled, settings.MaxPasskeysPerUser }))
            .WithName("GetPasskeyConfiguration");
        if (!settings.Enabled) return;

        group.MapPost("/authentication/options", OptionsAsync)
            .LimitAccountRequests().WithName("MakePasskeyAuthenticationOptions");
        group.MapPost("/authentication", AuthenticateAsync)
            .WithMetadata(new RequestSizeLimitAttribute(65536))
            .LimitAccountRequests().WithName("AuthenticateWithPasskey");
        endpoints.MapPasskeyManagement();
    }

    private static async Task<IResult> OptionsAsync(
        HttpContext context, PasskeyOptionsRequest request, PasskeyClientValidator clients,
        IPasskeyHandler<ApplicationUser> handler, PasskeyChallenges challenges, CancellationToken token)
    {
        if (!await clients.IsValidPublicAuthorizationClientAsync(request.ClientId, token))
            return PasskeyErrors.Invalid();

        var options = await handler.MakeRequestOptionsAsync(null, context);
        await challenges.StoreAsync(context, $"login:{request.ClientId}", options.AssertionState!);
        return Results.Content(options.RequestOptionsJson, "application/json");
    }

    private static async Task<IResult> AuthenticateAsync(
        HttpContext context, PasskeyAuthenticationRequest request, PasskeyClientValidator clients,
        IPasskeyHandler<ApplicationUser> handler, PasskeyChallenges challenges,
        PasskeySignInManager signIn, IOptions<MfaOptions> mfa, IAuditLogger audit, CancellationToken token)
    {
        if (request.Credential.ValueKind != JsonValueKind.Object ||
            !await clients.IsValidPublicAuthorizationClientAsync(request.ClientId, token)) return PasskeyErrors.Invalid();

        var state = await challenges.TakeAsync(context, $"login:{request.ClientId}");
        if (state is null) return PasskeyErrors.Invalid();

        var assertion = await handler.PerformAssertionAsync(new()
        {
            HttpContext = context,
            AssertionState = state,
            CredentialJson = request.Credential.GetRawText()
        });

        if (assertion.Succeeded && assertion.Passkey.IsUserVerified)
        {
            var result = await signIn.CompleteAsync(assertion.User, assertion.Passkey, token);
            if (result.Succeeded || result.RequiresTwoFactor)
            {
                await audit.LogAsync(AuditEventTypes.PasskeyVerified, assertion.User.Id,
                    new { request.ClientId, result.RequiresTwoFactor }, token);
                return result.RequiresTwoFactor
                    ? await LoginEndpoint.ChallengeAsync(assertion.User, signIn.UserManager, mfa.Value)
                    : Results.Ok(new { request.ClientId, authenticationMethod = "passkey" });
            }
        }

        await audit.LogAnonymousAsync(AuditEventTypes.PasskeyFailed, new { request.ClientId }, token);
        return PasskeyErrors.Invalid();
    }
}
