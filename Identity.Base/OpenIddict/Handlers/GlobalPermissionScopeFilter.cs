using System.Collections.Immutable;
using System.Security.Claims;
using Identity.Base.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Identity.Base.OpenIddict.Handlers;

internal sealed class GlobalPermissionScopeFilter(
    IOpenIddictScopeManager scopeManager,
    IOpenIddictApplicationStore<OpenIddictApplication> applications,
    ILogger<GlobalPermissionScopeFilter>? logger = null,
    IGlobalUserScopePolicy? userPolicy = null,
    IServicePrincipalAdminScopeGrant? servicePrincipalPolicy = null)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    private const string Admin = IdentityAdminScope.Name;
    private const string PermissionsClaim = "identity.permissions";

    public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        if (context.Principal is not { } principal) return;

        var scopes = principal.GetScopes();
        var resources = principal.GetResources();
        var adminClaims = principal.FindAll(PermissionsClaim)
            .Where(claim => SplitPermissions(claim).Contains(Admin, StringComparer.OrdinalIgnoreCase)).ToArray();
        var checkAdmin = scopes.Contains(Admin) || resources.Contains(Admin) || adminClaims.Length != 0;
        var isUser = IsUserGrant(context) && principal.GetClaim("identity.principal_type") != "ServicePrincipal";
        var mappings = isUser ? userPolicy?.RequiredGlobalPermissionByScope : null;
        if (!checkAdmin && (mappings is null || !scopes.Any(mappings.ContainsKey))) return;

        var permissions = await ReadGlobalGrantsAsync(context, principal, isUser);
        var adminGranted = checkAdmin && permissions.Contains(Admin, StringComparer.OrdinalIgnoreCase)
            && await ClientMayRequestAdminAsync(context, principal);
        if (!adminGranted) RemoveAdminPermission(adminClaims);

        var granted = scopes.Where(scope => scope == Admin ? adminGranted :
            mappings is null || !mappings.TryGetValue(scope, out var required) ||
            permissions.Contains(required, StringComparer.OrdinalIgnoreCase)).ToImmutableArray();
        var narrowedRefresh = context.Request.IsRefreshTokenGrantType() && !string.IsNullOrEmpty(context.Request.Scope)
            && !context.Request.GetScopes().Contains(Admin);
        var keepAdminResource = granted.Contains(Admin) && !narrowedRefresh;
        if (granted.Length == scopes.Length)
        {
            if (!keepAdminResource && resources.Contains(Admin))
                principal.SetResources(resources.Remove(Admin));
            return;
        }

        // A code/refresh token may already be bound to only some of the registered resources.
        var permittedResources = resources.ToHashSet(StringComparer.Ordinal);
        var requested = context.Request.GetResources();
        if (!requested.IsEmpty) permittedResources.IntersectWith(requested);
        if (!keepAdminResource) permittedResources.Remove(Admin);

        var retained = new List<string>();
        await foreach (var resource in scopeManager.ListResourcesAsync(granted, context.CancellationToken))
        {
            if (permittedResources.Contains(resource)) retained.Add(resource);
        }
        principal.SetScopes(granted);
        principal.SetResources(retained);
    }

    private async Task<bool> ClientMayRequestAdminAsync(
        OpenIddictServerEvents.ProcessSignInContext context, ClaimsPrincipal principal)
    {
        var clientId = context.ClientId;
        if (clientId is null && context.EndpointType == OpenIddictServerEndpointType.EndUserVerification
            && principal.GetPresenters() is [var presenter])
        {
            clientId = presenter;
        }
        if (string.IsNullOrEmpty(clientId)) return false;

        try
        {
            // Another issuer instance may have updated the shared store since this client was cached.
            var client = await applications.FindByClientIdAsync(clientId, context.CancellationToken);
            if (client?.ClientId != clientId) return false;
            var permissions = await applications.GetPermissionsAsync(client, context.CancellationToken);
            return permissions.Contains(OpenIddictConstants.Permissions.Prefixes.Scope + Admin, StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger?.LogWarning(exception, "Withholding the admin scope because the client permission could not be verified.");
            return false;
        }
    }

    private async Task<IReadOnlyList<string>> ReadGlobalGrantsAsync(
        OpenIddictServerEvents.ProcessSignInContext context, ClaimsPrincipal principal, bool isUser)
    {
        if (!Guid.TryParse(principal.GetClaim(OpenIddictConstants.Claims.Subject), out var subjectId)) return [];

        try
        {
            if (isUser && userPolicy is not null)
                return await userPolicy.GetPermissionsAsync(subjectId, context.CancellationToken);

            if (context.Request.IsClientCredentialsGrantType() && servicePrincipalPolicy is not null
                && principal.GetClaim("identity.principal_type") == "ServicePrincipal"
                && context.ClientId is { Length: > 0 } clientId
                && clientId == principal.GetClaim(OpenIddictConstants.Claims.ClientId)
                && await servicePrincipalPolicy.HasGrantAsync(clientId, subjectId, context.CancellationToken))
            {
                return [Admin];
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger?.LogWarning(exception, "Withholding privileged scopes because global grants could not be verified.");
        }
        return [];
    }

    private static string[] SplitPermissions(Claim claim) =>
        claim.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void RemoveAdminPermission(IEnumerable<Claim> claims)
    {
        foreach (var claim in claims)
        {
            var retained = SplitPermissions(claim).Where(name => !string.Equals(name, Admin, StringComparison.OrdinalIgnoreCase));
            var value = string.Join(' ', retained);
            var identity = claim.Subject!;
            identity.RemoveClaim(claim);
            if (value.Length == 0) continue;
            var replacement = new Claim(claim.Type, value, claim.ValueType, claim.Issuer, claim.OriginalIssuer);
            foreach (var property in claim.Properties) replacement.Properties[property.Key] = property.Value;
            identity.AddClaim(replacement);
        }
    }

    private static bool IsUserGrant(OpenIddictServerEvents.ProcessSignInContext context) =>
        context.EndpointType == OpenIddictServerEndpointType.EndUserVerification ||
        context.Request.IsAuthorizationCodeFlow() || context.Request.IsHybridFlow() || context.Request.IsImplicitFlow()
        || context.Request.IsAuthorizationCodeGrantType() || context.Request.IsRefreshTokenGrantType()
        || context.Request.IsPasswordGrantType() || context.Request.IsDeviceCodeGrantType();

    private static readonly OpenIddictServerHandlerDescriptor Descriptor =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseScopedHandler<GlobalPermissionScopeFilter>()
            .SetOrder(OpenIddictServerHandlers.InferResources.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    internal static void Register(IServiceCollection services)
    {
        services.TryAdd(Descriptor.ServiceDescriptor);
        services.Configure<OpenIddictServerOptions>(options =>
        {
            if (!options.Handlers.Contains(Descriptor)) options.Handlers.Add(Descriptor);
        });
    }
}
