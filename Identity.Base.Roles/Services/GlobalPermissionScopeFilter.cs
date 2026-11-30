using System.Collections.Immutable;
using Identity.Base.Roles.Options;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Identity.Base.Roles.Services;

internal sealed class GlobalPermissionScopeFilter(
    IRoleAssignmentService globalRoles,
    IOpenIddictScopeManager scopeManager,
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
        var granted = scopes.Where(scope =>
            !required.TryGetValue(scope, out var permission) || permissions.Contains(permission, StringComparer.OrdinalIgnoreCase))
            .ToImmutableArray();
        if (granted.Length == scopes.Length)
        {
            return;
        }

        // A code or refresh token may already be bound to a subset of the scope's registered resources.
        var resources = principal.GetResources().ToHashSet(StringComparer.Ordinal);
        var requestedResources = context.Request.GetResources();
        if (!requestedResources.IsEmpty)
        {
            resources.IntersectWith(requestedResources);
        }

        var grantedResources = new List<string>();
        await foreach (var resource in scopeManager.ListResourcesAsync(granted, context.CancellationToken))
        {
            if (resources.Contains(resource))
            {
                grantedResources.Add(resource);
            }
        }

        principal.SetScopes(granted);
        principal.SetResources(grantedResources);
    }

    private static bool IsUserGrant(OpenIddictRequest request) =>
        request.IsAuthorizationCodeFlow() || request.IsHybridFlow() || request.IsImplicitFlow()
        || request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType()
        || request.IsPasswordGrantType() || request.IsDeviceCodeGrantType();

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseScopedHandler<GlobalPermissionScopeFilter>()
            .SetOrder(OpenIddictServerHandlers.InferResources.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();
}
