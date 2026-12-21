using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Identity.Base.Features.Authentication.Passkeys;

// Only the sign-in operation that verified a credential can grant a new passkey management window.
// Identity may issue or refresh an application cookie for many other reasons.
internal sealed class PasskeyVerification : IDisposable
{
    private const string Method = ".identity.passkeys.method";
    private const string VerifiedAt = ".identity.passkeys.verified-at";
    private const string Independent = "password-or-provider";
    private const string Passkey = "passkey";
    private static readonly object ActiveSignIn = new();
    private readonly HttpContext _context;

    private PasskeyVerification(HttpContext context, string? method)
    {
        _context = context;
        context.Items[ActiveSignIn] = method;
    }

    internal static PasskeyVerification PasswordOrProvider(HttpContext context) => new(context, Independent);

    internal static PasskeyVerification WithPasskey(HttpContext context) => new(context, Passkey);

    internal static async Task<PasskeyVerification> ContinueMfaAsync(HttpContext context)
    {
        var pending = await context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme);
        return new(context, pending.Succeeded ? pending.Properties?.GetString(Method) : null);
    }

    public void Dispose() => _context.Items.Remove(ActiveSignIn);

    internal static Task RecordSignInAsync(CookieSigningInContext context)
    {
        if (!context.HttpContext.Items.Remove(ActiveSignIn, out var value) ||
            value is not string method || method is not (Independent or Passkey))
            return Task.CompletedTask;

        // Carry only the primary method through the protected MFA ticket. Start the clock on completion.
        context.Properties.SetString(Method, method);
        if (context.Scheme.Name == IdentityConstants.ApplicationScheme)
        {
            var now = context.Options.TimeProvider!.GetUtcNow().ToUnixTimeSeconds();
            context.Properties.SetString(VerifiedAt, now.ToString(CultureInfo.InvariantCulture));
        }

        return Task.CompletedTask;
    }

    internal static bool AllowsWrite(AuthenticationProperties properties, string httpMethod, DateTimeOffset now)
    {
        // Old cookies only have .identity.verified, which did not distinguish sign-in from session creation.
        var allowed = properties.GetString(Method) switch
        {
            Independent => true,
            Passkey => HttpMethods.IsPut(httpMethod) || HttpMethods.IsDelete(httpMethod),
            _ => false
        };

        return allowed && long.TryParse(properties.GetString(VerifiedAt), CultureInfo.InvariantCulture, out var verified)
            && now.ToUnixTimeSeconds() - verified is >= 0 and <= 600;
    }
}
