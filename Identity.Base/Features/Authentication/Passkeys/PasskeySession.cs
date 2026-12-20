using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Security.Claims;
using Identity.Base.Identity;
using Identity.Base.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Identity.Base.Features.Authentication.Passkeys;

internal static class PasskeySession
{
    private const string VerifiedAt = ".identity.verified";
    private const string PendingStamp = ".identity.passkey-stamp";
    private static readonly object CurrentUser = new();

    public static Task RecordSignInAsync(CookieSigningInContext context)
    {
        context.Properties.Items.TryAdd(VerifiedAt,
            context.Options.TimeProvider!.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    public static Task RecordPendingStampAsync(CookieSigningInContext context)
    {
        if (context.HttpContext.Items[CurrentUser] is ApplicationUser user)
        {
            context.Properties.Items[PendingStamp] = user.SecurityStamp;
        }
        return Task.CompletedTask;
    }

    public static async Task ValidatePendingStampAsync(CookieValidatePrincipalContext context)
    {
        if (!context.Properties.Items.TryGetValue(PendingStamp, out var stamp)) return;

        var id = context.Principal?.FindFirstValue(ClaimTypes.Name);
        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
        var user = id is null ? null : await users.FindByIdAsync(id);
        if (user is null || stamp is null || user.SecurityStamp != stamp || await users.IsLockedOutAsync(user))
        {
            context.RejectPrincipal();
        }
    }

    public static void SetPendingUser(HttpContext context, ApplicationUser user) => context.Items[CurrentUser] = user;

    public static ApplicationUser GetUser(HttpContext context) => (ApplicationUser)context.Items[CurrentUser]!;

    public static async ValueTask<object?> RequireAccountAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var ticket = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (ticket.Principal is null || ticket.Properties is null) return Results.Unauthorized();

        var signIn = context.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = await signIn.ValidateSecurityStampAsync(ticket.Principal);
        if (user is null || !await signIn.CanSignInAsync(user) || await signIn.UserManager.IsLockedOutAsync(user))
            return Results.Unauthorized();

        if (!HttpMethods.IsGet(context.Request.Method) && !IsRecent(ticket, context))
            return PasskeyErrors.Reauthenticate();

        context.Items[CurrentUser] = user;
        return await next(invocation);
    }

    private static bool IsRecent(AuthenticateResult ticket, HttpContext context)
    {
        var time = context.RequestServices.GetRequiredService<TimeProvider>();
        return ticket.Properties!.Items.TryGetValue(VerifiedAt, out var value)
            && long.TryParse(value, CultureInfo.InvariantCulture, out var verified)
            && time.GetUtcNow().ToUnixTimeSeconds() - verified is >= 0 and <= 600;
    }

    public static async ValueTask<object?> RequireBrowserAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        context.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(context.Request.Method))
        {
            // Browsers must preflight the custom header, even for requests without a JSON body.
            var options = context.RequestServices.GetRequiredService<IOptions<PasskeyOptions>>().Value;
            var origin = context.Request.Headers.Origin.ToString();
            if (!context.Request.IsHttps || context.Request.Headers["X-Identity-Passkey"] != "1" ||
                !options.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        return await next(invocation);
    }
}
