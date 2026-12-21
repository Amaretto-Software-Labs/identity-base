using Identity.Base.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Identity.Base.Features.Authentication.Passkeys;

internal sealed class PasskeySignInManager(
    UserManager<ApplicationUser> users,
    IHttpContextAccessor accessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claims,
    IOptions<IdentityOptions> options,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation,
    IPasskeyUnitOfWork work)
    : SignInManager<ApplicationUser>(users, accessor, claims, options, logger, schemes, confirmation)
{
    internal async Task<SignInResult> CompleteAsync(ApplicationUser account, UserPasskeyInfo credential, CancellationToken token)
    {
        ApplicationUser? validated = null;
        var needsMfa = false;
        var change = await work.ExecuteAsync(account.Id, account.SecurityStamp, async operation =>
        {
            var (user, manager, repository) = operation;
            if (await PreSignInCheck(user) is not null) return PasskeyChange.Missing;
            var result = await repository.RecordAssertionAsync(user.Id, credential, token);
            if (result.Status != ChangeStatus.Saved) return result;
            needsMfa = await IsTwoFactorEnabledAsync(user) && !await IsTwoFactorClientRememberedAsync(user);
            if (!needsMfa && !(await manager.ResetAccessFailedCountAsync(user)).Succeeded)
                return PasskeyChange.Conflict;

            validated = user;
            return result;
        }, token);
        if (change.Status != ChangeStatus.Saved || validated is null) return SignInResult.Failed;

        // Identity's PasskeySignInAsync skips the host's second factor. Reuse its regular MFA transition.
        if (needsMfa)
        {
            await Context.SignOutAsync(IdentityConstants.ApplicationScheme);
            PasskeySession.SetPendingUser(Context, validated);
        }

        using var verification = PasskeyVerification.WithPasskey(Context);
        return await SignInOrTwoFactorAsync(validated, isPersistent: false, loginProvider: "passkey", bypassTwoFactor: false);
    }
}
