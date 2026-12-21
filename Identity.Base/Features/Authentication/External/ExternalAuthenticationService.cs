using System.Security.Claims;
using Identity.Base.Features.Authentication.Passkeys;
using Identity.Base.Identity;
using Identity.Base.Lifecycle;
using Identity.Base.Logging;
using Identity.Base.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace Identity.Base.Features.Authentication.External;

internal sealed class ExternalAuthenticationService
{
    private readonly IAuthenticationSchemeProvider _authenticationSchemeProvider;
    private readonly IExternalAuthenticationProviderRegistry _providerRegistry;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<ExternalAuthenticationService> _logger;
    private readonly IAuditLogger _auditLogger;
    private readonly IExternalReturnUrlValidator _returnUrlValidator;
    private readonly IExternalCallbackUriFactory _callbackUriFactory;
    private readonly ExternalAuthenticationOptions _externalAuthenticationOptions;
    private readonly IUserLifecycleHookDispatcher _lifecycleDispatcher;

    public ExternalAuthenticationService(
        IAuthenticationSchemeProvider authenticationSchemeProvider,
        IExternalAuthenticationProviderRegistry providerRegistry,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        ILogger<ExternalAuthenticationService> logger,
        IAuditLogger auditLogger,
        IExternalReturnUrlValidator returnUrlValidator,
        IExternalCallbackUriFactory callbackUriFactory,
        IOptions<ExternalAuthenticationOptions> externalAuthenticationOptions,
        IUserLifecycleHookDispatcher lifecycleDispatcher)
    {
        _authenticationSchemeProvider = authenticationSchemeProvider;
        _providerRegistry = providerRegistry;
        _signInManager = signInManager;
        _userManager = userManager;
        _logger = logger;
        _auditLogger = auditLogger;
        _returnUrlValidator = returnUrlValidator;
        _callbackUriFactory = callbackUriFactory;
        _externalAuthenticationOptions = externalAuthenticationOptions.Value;
        _lifecycleDispatcher = lifecycleDispatcher;
    }

    public async Task<IResult> StartAsync(HttpContext httpContext, string provider, string? returnUrl, string mode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scheme = await ResolveSchemeAsync(provider, cancellationToken);
        if (scheme is null)
        {
            return Results.Problem($"Unknown external provider '{provider}'.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!_returnUrlValidator.TryNormalize(returnUrl, out var sanitizedReturnUrl))
        {
            return Results.Problem("returnUrl must be a relative path or match a registered client redirect URI.", statusCode: StatusCodes.Status400BadRequest);
        }

        var normalizedMode = string.Equals(mode, ExternalAuthenticationConstants.ModeLink, StringComparison.OrdinalIgnoreCase)
            ? ExternalAuthenticationConstants.ModeLink
            : ExternalAuthenticationConstants.ModeLogin;

        string? userId = null;
        if (normalizedMode == ExternalAuthenticationConstants.ModeLink)
        {
            var authenticateResult = await httpContext.AuthenticateAsync(IdentityBaseAuthenticationSchemes.Account);

            if (!authenticateResult.Succeeded || authenticateResult.Principal is null)
            {
                return Results.Unauthorized();
            }

            httpContext.User = authenticateResult.Principal;

            var user = await ResolveCurrentUserAsync(authenticateResult.Principal);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            userId = user.Id.ToString();
        }

        var callbackUri = _callbackUriFactory.Create(httpContext, provider);
        var properties = _signInManager.ConfigureExternalAuthenticationProperties(scheme, callbackUri, userId);
        properties.Items[ExternalAuthenticationConstants.ModeKey] = normalizedMode;
        if (!string.IsNullOrWhiteSpace(sanitizedReturnUrl))
        {
            properties.Items[ExternalAuthenticationConstants.ReturnUrlKey] = sanitizedReturnUrl;
        }

        if (!string.IsNullOrEmpty(userId))
        {
            properties.Items[ExternalAuthenticationConstants.LinkUserIdKey] = userId;
        }

        await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        return Results.Challenge(properties, new[] { scheme });
    }

    public async Task<IResult> PrepareLinkSessionAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var user = await ResolveCurrentUserAsync(httpContext.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        await _signInManager.SignInAsync(user, isPersistent: false);
        return Results.NoContent();
    }

    public async Task<IResult> HandleCallbackAsync(HttpContext httpContext, string provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scheme = await ResolveSchemeAsync(provider, cancellationToken);
        if (scheme is null)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return Results.Problem($"Unknown external provider '{provider}'.", statusCode: StatusCodes.Status400BadRequest);
        }

        ApplicationUser? currentUser = null;
        if (httpContext.User.Identity?.IsAuthenticated == true)
        {
            currentUser = await _userManager.GetUserAsync(httpContext.User);
        }

        var currentUserId = currentUser is null ? null : currentUser.Id.ToString();
        ExternalLoginInfo? info = await _signInManager.GetExternalLoginInfoAsync(currentUserId);
        if (info is null)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return Results.Problem("Unable to load external login information.", statusCode: StatusCodes.Status400BadRequest);
        }

        var mode = info.AuthenticationProperties?.Items.TryGetValue(ExternalAuthenticationConstants.ModeKey, out var modeValue) == true
            ? modeValue
            : ExternalAuthenticationConstants.ModeLogin;

        var returnUrl = info.AuthenticationProperties?.Items.TryGetValue(ExternalAuthenticationConstants.ReturnUrlKey, out var storedReturnUrl) == true
            ? storedReturnUrl
            : null;

        if (!_returnUrlValidator.TryNormalize(returnUrl, out var sanitizedReturnUrl))
        {
            sanitizedReturnUrl = null;
        }

        if (string.Equals(mode, ExternalAuthenticationConstants.ModeLink, StringComparison.OrdinalIgnoreCase))
        {
            var linkUserId = info.AuthenticationProperties?.Items.TryGetValue(ExternalAuthenticationConstants.LinkUserIdKey, out var storedUserId) == true
                ? storedUserId
                : null;

            if (currentUser is null && !string.IsNullOrWhiteSpace(linkUserId))
            {
                if (Guid.TryParse(linkUserId, out _))
                {
                    currentUser = await _userManager.FindByIdAsync(linkUserId);
                }
            }

            if (currentUser is null)
            {
                var authenticateResult = await httpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
                if (authenticateResult.Succeeded && authenticateResult.Principal is not null)
                {
                    currentUser = await _userManager.GetUserAsync(authenticateResult.Principal);
                    httpContext.User = authenticateResult.Principal;
                }
            }

            return await HandleLinkAsync(httpContext, currentUser, info, sanitizedReturnUrl, cancellationToken);
        }

        return await HandleSignInAsync(httpContext, info, sanitizedReturnUrl, cancellationToken);
    }

    public async Task<IResult> UnlinkAsync(HttpContext httpContext, string provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scheme = await ResolveSchemeAsync(provider, cancellationToken);
        if (scheme is null)
        {
            return Results.Problem($"Unknown external provider '{provider}'.", statusCode: StatusCodes.Status400BadRequest);
        }

        var user = await ResolveCurrentUserAsync(httpContext.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var logins = await _userManager.GetLoginsAsync(user);
        var login = logins.FirstOrDefault(login => string.Equals(login.LoginProvider, scheme, StringComparison.OrdinalIgnoreCase));
        if (login is null)
        {
            return Results.Problem($"External provider '{provider}' is not linked to this account.", statusCode: StatusCodes.Status400BadRequest);
        }

        var hasPassword = await _userManager.HasPasswordAsync(user);
        if (!hasPassword && !await HasOtherProviderAsync(logins, login))
        {
            return Results.Problem(
                "Cannot unlink the last sign-in method. Set a password or link another external provider first.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await _userManager.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
        if (!result.Succeeded)
        {
            return Results.Problem("Failed to unlink external provider.", statusCode: StatusCodes.Status400BadRequest);
        }

        await _signInManager.RefreshSignInAsync(user);
        await _auditLogger.LogAsync(AuditEventTypes.ExternalUnlinked, user.Id, new { Provider = login.LoginProvider }, cancellationToken);
        return Results.Ok(new { message = $"Provider '{provider}' unlinked." });
    }

    private async Task<bool> HasOtherProviderAsync(IEnumerable<UserLoginInfo> logins, UserLoginInfo removed)
    {
        foreach (var login in logins)
        {
            if (login != removed && _providerRegistry.HasScheme(login.LoginProvider) &&
                await _authenticationSchemeProvider.GetSchemeAsync(login.LoginProvider) is not null)
                return true;
        }

        return false;
    }

    private async Task<ApplicationUser?> ResolveCurrentUserAsync(ClaimsPrincipal principal)
    {
        var user = await _userManager.GetUserAsync(principal);
        if (user is not null)
        {
            return user;
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue(OpenIddictConstants.Claims.Subject);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        if (!Guid.TryParse(userId, out _))
        {
            return null;
        }

        return await _userManager.FindByIdAsync(userId);
    }

    private async Task<IResult> HandleLinkAsync(HttpContext httpContext, ApplicationUser? currentUser, ExternalLoginInfo info, string? returnUrl, CancellationToken cancellationToken)
    {
        if (currentUser is null)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return Results.Unauthorized();
        }

        var addLoginResult = await _userManager.AddLoginAsync(currentUser, info);

        if (!addLoginResult.Succeeded)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            var description = string.Join(", ", addLoginResult.Errors.Select(error => error.Description));
            _logger.LogWarning("Failed to link provider {Provider} for user {UserId}: {Errors}", info.LoginProvider, currentUser.Id, description);
            return CreateLinkResponse(returnUrl, "error", description);
        }

        await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        await SyncConfiguredExternalClaimsAsync(currentUser, info.Principal, cancellationToken);
        await _signInManager.RefreshSignInAsync(currentUser);
        _logger.LogInformation("Linked provider {Provider} for user {UserId}", info.LoginProvider, currentUser.Id);
        await _auditLogger.LogAsync(AuditEventTypes.ExternalLinked, currentUser.Id, new { Provider = info.LoginProvider }, cancellationToken);
        return CreateLinkResponse(returnUrl, "linked", null);
    }

    private async Task<Microsoft.AspNetCore.Identity.SignInResult> SignInWithProviderAsync(HttpContext context, ExternalLoginInfo info)
    {
        using var verification = PasskeyVerification.PasswordOrProvider(context);
        return await _signInManager.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);
    }

    private async Task<IResult> HandleSignInAsync(HttpContext httpContext, ExternalLoginInfo info, string? returnUrl, CancellationToken cancellationToken)
    {
        var signInResult = await SignInWithProviderAsync(httpContext, info);
        if (signInResult.Succeeded)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            _logger.LogInformation("User signed in with {Provider}", info.LoginProvider);
            var existing = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
            if (existing is not null)
            {
                await SyncConfiguredExternalClaimsAsync(existing, info.Principal, cancellationToken);
                using var verification = PasskeyVerification.PasswordOrProvider(httpContext);
                await _signInManager.SignInWithClaimsAsync(
                    existing,
                    isPersistent: false,
                    [new Claim(ClaimTypes.AuthenticationMethod, info.LoginProvider)]);
                await _auditLogger.LogAsync(AuditEventTypes.ExternalLogin, existing.Id, new { Provider = info.LoginProvider }, cancellationToken);
            }
            return CreateLoginResponse(returnUrl, "success", null, requiresTwoFactor: false, methods: null);
        }

        if (signInResult.RequiresTwoFactor || signInResult.IsLockedOut || signInResult.IsNotAllowed)
        {
            return await HandleSignInFailureAsync(httpContext, returnUrl, signInResult);
        }

        var externalEmail = info.Principal.FindFirstValue(ClaimTypes.Email);
        ApplicationUser? existingByEmail = null;
        if (!string.IsNullOrWhiteSpace(externalEmail))
        {
            existingByEmail = await _userManager.FindByEmailAsync(externalEmail);
        }

        if (existingByEmail is not null && !_externalAuthenticationOptions.AutoLinkByEmailOnLogin)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return CreateLoginResponse(
                returnUrl,
                "error",
                "External provider is not linked to this account. Sign in and link it first.",
                requiresTwoFactor: false,
                methods: null);
        }

        if (existingByEmail is not null
            && _externalAuthenticationOptions.RequireVerifiedEmailForAutoLinkByEmail
            && !IsExternalEmailVerified(info.Principal))
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return CreateLoginResponse(
                returnUrl,
                "error",
                "External account email is not verified by the provider.",
                requiresTwoFactor: false,
                methods: null);
        }

        if (existingByEmail is not null && _userManager.SupportsUserLockout && await _userManager.IsLockedOutAsync(existingByEmail))
        {
            return await HandleSignInFailureAsync(httpContext, returnUrl, Microsoft.AspNetCore.Identity.SignInResult.LockedOut);
        }

        if (existingByEmail is null
            && (string.IsNullOrWhiteSpace(externalEmail) || !IsExternalEmailVerified(info.Principal)))
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return CreateLoginResponse(
                returnUrl,
                "error",
                "External account must provide a verified email address.",
                requiresTwoFactor: false,
                methods: null);
        }

        var user = existingByEmail;
        UserLifecycleContext? registrationContext = null;
        if (user is null)
        {
            var userName = externalEmail ?? $"{info.LoginProvider}_{info.ProviderKey}";
            user = new ApplicationUser
            {
                UserName = userName,
                Email = externalEmail,
                EmailConfirmed = !string.IsNullOrWhiteSpace(externalEmail) && IsExternalEmailVerified(info.Principal),
                DisplayName = info.Principal.FindFirstValue(ClaimTypes.Name) ?? userName
            };

            registrationContext = new UserLifecycleContext(
                UserLifecycleEvent.Registration,
                user,
                Source: nameof(ExternalAuthenticationService),
                Items: new Dictionary<string, object?>
                {
                    ["Provider"] = info.LoginProvider,
                    ["ProviderKey"] = info.ProviderKey
                });

            try
            {
                await _lifecycleDispatcher.EnsureCanRegisterAsync(registrationContext, cancellationToken);
            }
            catch (LifecycleHookRejectedException exception)
            {
                await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                return CreateLoginResponse(returnUrl, "error", exception.Message, requiresTwoFactor: false, methods: null);
            }

            var createResult = await _userManager.CreateAsync(user);
            if (!createResult.Succeeded)
            {
                var description = string.Join(", ", createResult.Errors.Select(error => error.Description));
                _logger.LogWarning("Failed to create user for external login {Provider}: {Errors}", info.LoginProvider, description);
                await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                return CreateLoginResponse(returnUrl, "error", "Unable to create or locate user for external login.", requiresTwoFactor: false, methods: null);
            }
        }

        if (!await _userManager.IsEmailConfirmedAsync(user))
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return CreateLoginResponse(
                returnUrl,
                "error",
                "Email confirmation is required before signing in.",
                requiresTwoFactor: false,
                methods: null);
        }

        if (!await _signInManager.CanSignInAsync(user))
        {
            return await HandleSignInFailureAsync(httpContext, returnUrl, Microsoft.AspNetCore.Identity.SignInResult.NotAllowed);
        }

        var addLoginResult = await _userManager.AddLoginAsync(user, info);
        if (!addLoginResult.Succeeded)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            var description = string.Join(", ", addLoginResult.Errors.Select(error => error.Description));
            _logger.LogWarning("Failed to associate external login {Provider} for user {UserId}: {Errors}", info.LoginProvider, user.Id, description);

            if (registrationContext is not null)
            {
                var deleteResult = await _userManager.DeleteAsync(user);
                if (!deleteResult.Succeeded)
                {
                    _logger.LogError(
                        "Failed to compensate external registration for user {UserId}: {Errors}",
                        user.Id,
                        string.Join(", ", deleteResult.Errors.Select(error => error.Description)));
                }
            }

            return CreateLoginResponse(returnUrl, "error", "Unable to associate external login.", requiresTwoFactor: false, methods: null);
        }

        await SyncConfiguredExternalClaimsAsync(user, info.Principal, cancellationToken);
        if (registrationContext is not null)
        {
            await _lifecycleDispatcher.NotifyUserRegisteredAsync(registrationContext, cancellationToken);
        }

        signInResult = await SignInWithProviderAsync(httpContext, info);
        if (!signInResult.Succeeded)
        {
            return await HandleSignInFailureAsync(httpContext, returnUrl, signInResult);
        }
        await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        _logger.LogInformation(
            registrationContext is null
                ? "User {UserId} linked and signed in via {Provider} external login"
                : "User {UserId} created via {Provider} external login",
            user.Id,
            info.LoginProvider);
        await _auditLogger.LogAsync(
            AuditEventTypes.ExternalLogin,
            user.Id,
            new { Provider = info.LoginProvider, Created = registrationContext is not null },
            cancellationToken);
        return CreateLoginResponse(returnUrl, "success", null, requiresTwoFactor: false, methods: null);
    }

    private async Task SyncConfiguredExternalClaimsAsync(ApplicationUser user, ClaimsPrincipal externalPrincipal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var configuredClaimTypes = (_externalAuthenticationOptions.PersistedClaimTypes ?? [])
            .Where(static claimType => !string.IsNullOrWhiteSpace(claimType))
            .Select(static claimType => claimType.Trim())
            .ToHashSet(StringComparer.Ordinal);
        if (configuredClaimTypes.Count == 0)
        {
            return;
        }

        var desiredClaims = externalPrincipal.Claims
            .Where(claim =>
                configuredClaimTypes.Contains(claim.Type)
                && !string.IsNullOrWhiteSpace(claim.Value))
            .Select(static claim => new Claim(claim.Type, claim.Value))
            .DistinctBy(static claim => (claim.Type, claim.Value))
            .ToList();

        var existingClaims = await _userManager.GetClaimsAsync(user).ConfigureAwait(false);
        var claimsToRemove = existingClaims
            .Where(claim => configuredClaimTypes.Contains(claim.Type)
                && !desiredClaims.Any(desired => ClaimsMatch(desired, claim)))
            .ToList();
        if (claimsToRemove.Count > 0)
        {
            var removeResult = await _userManager.RemoveClaimsAsync(user, claimsToRemove).ConfigureAwait(false);
            if (!removeResult.Succeeded)
            {
                _logger.LogWarning(
                    "Failed to remove stale external provider claims for user {UserId}: {Errors}",
                    user.Id,
                    string.Join(", ", removeResult.Errors.Select(error => error.Description)));
                return;
            }
        }

        var currentClaims = existingClaims
            .Where(claim => !claimsToRemove.Any(removed => ClaimsMatch(removed, claim)))
            .ToList();
        var claimsToAdd = desiredClaims
            .Where(desired => !currentClaims.Any(existing => ClaimsMatch(existing, desired)))
            .ToList();
        if (claimsToAdd.Count == 0)
        {
            return;
        }

        var addResult = await _userManager.AddClaimsAsync(user, claimsToAdd).ConfigureAwait(false);
        if (!addResult.Succeeded)
        {
            _logger.LogWarning(
                "Failed to persist external provider claims for user {UserId}: {Errors}",
                user.Id,
                string.Join(", ", addResult.Errors.Select(error => error.Description)));
        }
    }

    private static bool ClaimsMatch(Claim left, Claim right)
        => string.Equals(left.Type, right.Type, StringComparison.Ordinal)
           && string.Equals(left.Value, right.Value, StringComparison.Ordinal);

    private static bool IsExternalEmailVerified(ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue("email_verified")
            ?? principal.FindFirstValue("verified_email");

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        return string.Equals(value, "1", StringComparison.Ordinal);
    }

    private async Task<IResult> HandleSignInFailureAsync(HttpContext httpContext, string? returnUrl, Microsoft.AspNetCore.Identity.SignInResult signInResult)
    {
        if (signInResult.RequiresTwoFactor)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            var twoFactorUser = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (twoFactorUser is not null)
            {
                var providers = await _userManager.GetValidTwoFactorProvidersAsync(twoFactorUser);
                var methods = providers
                    .Select(MapTwoFactorProvider)
                    .Where(static method => method is not null)
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Append("recovery")
                    .ToList();

                return CreateLoginResponse(returnUrl, "requiresTwoFactor", null, requiresTwoFactor: true, methods: methods);
            }

            return CreateLoginResponse(returnUrl, "requiresTwoFactor", null, requiresTwoFactor: true, methods: new List<string> { "authenticator" });
        }

        if (signInResult.IsLockedOut)
        {
            await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return CreateLoginResponse(returnUrl, "locked", "User account is locked out.", requiresTwoFactor: false, methods: null);
        }

        await httpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        return CreateLoginResponse(returnUrl, "error", "Sign-in was not permitted.", requiresTwoFactor: false, methods: null);
    }

    private static string? MapTwoFactorProvider(string provider)
    {
        if (string.Equals(provider, TokenOptions.DefaultAuthenticatorProvider, StringComparison.OrdinalIgnoreCase))
        {
            return "authenticator";
        }

        if (string.Equals(provider, TokenOptions.DefaultPhoneProvider, StringComparison.OrdinalIgnoreCase))
        {
            return "sms";
        }

        if (string.Equals(provider, TokenOptions.DefaultEmailProvider, StringComparison.OrdinalIgnoreCase))
        {
            return "email";
        }

        return null;
    }

    private async Task<string?> ResolveSchemeAsync(string provider, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var normalized = provider.Trim();
        if (!_providerRegistry.TryResolve(normalized, out var registration))
        {
            return null;
        }

        var schemeHint = registration.Scheme;

        var resolved = await _authenticationSchemeProvider.GetSchemeAsync(schemeHint);
        if (resolved is null)
        {
            var schemes = await _authenticationSchemeProvider.GetAllSchemesAsync();
            resolved = schemes.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, schemeHint, StringComparison.OrdinalIgnoreCase));
        }

        if (resolved is not null)
        {
            return resolved.Name;
        }

        return null;
    }

    private IResult CreateLinkResponse(string? returnUrl, string status, string? message)
    {
        if (_returnUrlValidator.TryNormalize(returnUrl, out var sanitizedReturnUrl) && !string.IsNullOrWhiteSpace(sanitizedReturnUrl))
        {
            var redirected = QueryHelpers.AddQueryString(sanitizedReturnUrl, new Dictionary<string, string?>
            {
                ["status"] = status,
                ["message"] = message
            });
            return Results.Redirect(redirected);
        }

        return Results.Ok(new { status, message });
    }

    private IResult CreateLoginResponse(string? returnUrl, string status, string? message, bool requiresTwoFactor, IReadOnlyCollection<string>? methods)
    {
        if (_returnUrlValidator.TryNormalize(returnUrl, out var sanitizedReturnUrl) && !string.IsNullOrWhiteSpace(sanitizedReturnUrl))
        {
            var query = new Dictionary<string, string?>
            {
                ["status"] = status,
                ["message"] = message,
                ["requiresTwoFactor"] = requiresTwoFactor ? "true" : "false"
            };

            if (methods is not null && methods.Count > 0)
            {
                query["methods"] = string.Join(',', methods);
            }

            var redirected = QueryHelpers.AddQueryString(sanitizedReturnUrl, query);
            return Results.Redirect(redirected);
        }

        return Results.Ok(new
        {
            status,
            message,
            requiresTwoFactor,
            methods
        });
    }

}
