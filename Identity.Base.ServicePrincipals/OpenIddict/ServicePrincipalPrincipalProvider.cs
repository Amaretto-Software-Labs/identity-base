using System.Security.Claims;
using Identity.Base.Abstractions;
using Identity.Base.OpenIddict;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Claims;
using Identity.Base.ServicePrincipals.Data;
using Identity.Base.ServicePrincipals.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace Identity.Base.ServicePrincipals.OpenIddict;

internal sealed class ServicePrincipalPrincipalProvider(
    ServicePrincipalDbContext dbContext,
    IRoleDbContext roleDbContext,
    IOptions<ServicePrincipalOptions> options)
    : IClientCredentialsPrincipalProvider, IManagedClientCredentialsClientResolver, IServicePrincipalAdminScopeGrant
{
    public Task<bool> IsManagedAsync(string clientId, CancellationToken cancellationToken = default) =>
        dbContext.ServicePrincipals.AsNoTracking()
            .AnyAsync(item => item.ClientId == clientId && !item.IsDisabled, cancellationToken);

    public async Task<bool> HasGrantAsync(string clientId, Guid subjectId, CancellationToken cancellationToken)
    {
        var registeredClient = await dbContext.ServicePrincipals
            .Where(item => item.Id == subjectId && !item.IsDisabled)
            .Select(item => item.ClientId)
            .SingleOrDefaultAsync(cancellationToken);
        if (registeredClient is null || !string.Equals(registeredClient, clientId, StringComparison.Ordinal))
        {
            return false;
        }

        var permissions = await GetPermissionNames(subjectId).ToListAsync(cancellationToken);
        return permissions.Contains(IdentityAdminScope.Name, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ClaimsPrincipal?> CreatePrincipalAsync(
        string clientId,
        IReadOnlyList<string> scopes,
        CancellationToken cancellationToken = default)
    {
        var servicePrincipal = await dbContext.ServicePrincipals.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ClientId == clientId, cancellationToken);
        if (servicePrincipal is null)
        {
            return null;
        }
        if (servicePrincipal.IsDisabled)
        {
            throw new InvalidOperationException("A disabled service principal passed client authentication.");
        }

        var permissions = await GetPermissionNames(servicePrincipal.Id).ToListAsync(cancellationToken);

        var identity = new ClaimsIdentity("ServicePrincipal", OpenIddictConstants.Claims.Name, OpenIddictConstants.Claims.Role);
        var principal = new ClaimsPrincipal(identity);
        principal.SetClaim(OpenIddictConstants.Claims.Subject, servicePrincipal.Id.ToString("D"));
        principal.SetClaim(OpenIddictConstants.Claims.ClientId, servicePrincipal.ClientId);
        principal.SetClaim(OpenIddictConstants.Claims.Name, servicePrincipal.DisplayName);
        principal.SetClaim("identity.principal_type", "ServicePrincipal");
        var permissionClaim = string.Join(' ', permissions
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Select(permission => permission.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(permission => permission, StringComparer.OrdinalIgnoreCase));
        if (permissionClaim.Length > 0)
        {
            identity.AddClaim(new Claim(RoleClaimTypes.Permissions, permissionClaim));
        }
        principal.SetAccessTokenLifetime(options.Value.AccessTokenLifetime);
        return principal;
    }

    private IQueryable<string> GetPermissionNames(Guid servicePrincipalId) =>
        roleDbContext.ServicePrincipalRoles
            .Where(assignment => assignment.ServicePrincipalId == servicePrincipalId)
            .Join(roleDbContext.RolePermissions, assignment => assignment.RoleId, grant => grant.RoleId,
                (_, grant) => grant.PermissionId)
            .Join(roleDbContext.Permissions, id => id, permission => permission.Id, (_, permission) => permission.Name)
            .Distinct();
}
