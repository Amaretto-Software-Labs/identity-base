using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Identity.Base.Options;

internal sealed class PasskeyIdentityOptionsConfigurator(IOptions<PasskeyOptions> options)
    : IConfigureOptions<IdentityPasskeyOptions>
{
    public void Configure(IdentityPasskeyOptions identity)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        identity.ServerDomain = settings.ServerDomain;
        identity.AuthenticatorTimeout = TimeSpan.FromSeconds(settings.AuthenticatorTimeoutSeconds);
        identity.ChallengeSize = 32;
        identity.UserVerificationRequirement = "required";
        identity.ResidentKeyRequirement = "required";
        identity.AttestationConveyancePreference = "none";
        identity.ValidateOrigin = context => ValueTask.FromResult(
            context.CrossOrigin != true &&
            string.Equals(context.Origin, context.HttpContext.Request.Headers.Origin, StringComparison.OrdinalIgnoreCase) &&
            settings.AllowedOrigins.Contains(context.Origin, StringComparer.OrdinalIgnoreCase));
    }
}
