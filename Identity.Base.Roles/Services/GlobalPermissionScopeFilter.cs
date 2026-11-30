using Identity.Base.Roles.Options;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Identity.Base.Roles.Services;

internal sealed class GlobalPermissionScopeFilter(
    IRoleAssignmentService globalRoles,
    IOptions<RoleConfigurationOptions> options)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        var required = options.Value.RequiredGlobalPermissionByScope;
        var principal = context.Principal;
        if (principal is null || required.Count == 0 || !IsUserGrant(context.Request))
        {
            return;
        }

        var scopes = principal.GetScopes();
        if (!scopes.Any(required.ContainsKey))
        {
            return;
        }

        var permissions = Guid.TryParse(principal.GetClaim(OpenIddictConstants.Claims.Subject), out var userId)
            ? await globalRoles.GetEffectivePermissionsAsync(userId, context.CancellationToken).ConfigureAwait(false)
            : Array.Empty<string>();
        principal.SetScopes(scopes.Where(scope =>
            !required.TryGetValue(scope, out var permission) || permissions.Contains(permission, StringComparer.OrdinalIgnoreCase)));
    }

    private static bool IsUserGrant(OpenIddictRequest request) =>
        request.IsAuthorizationCodeFlow() || request.IsHybridFlow() || request.IsImplicitFlow()
        || request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType()
        || request.IsPasswordGrantType() || request.IsDeviceCodeGrantType();

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseScopedHandler<GlobalPermissionScopeFilter>()
            .SetOrder(int.MinValue + 5030)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();
}
