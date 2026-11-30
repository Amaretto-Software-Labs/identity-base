using System.Security.Claims;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Identity.Base.Roles.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Identity.Base.Admin.Authorization;

public sealed class GlobalRoleDelegation(
    IAuthorizationService authorization,
    IRoleDbContext db,
    IOptions<RoleConfigurationOptions> options)
{
    public Task<bool> CanDelegateByNameAsync(ClaimsPrincipal caller, string requiredPermission,
        IReadOnlyCollection<string> roleNames, CancellationToken cancellationToken) =>
        CanDelegateAsync(caller, requiredPermission, db.Roles.Where(role => roleNames.Contains(role.Name)),
            roleNames.Count, cancellationToken);

    public Task<bool> CanDelegateByIdAsync(ClaimsPrincipal caller, string requiredPermission,
        IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken) =>
        CanDelegateAsync(caller, requiredPermission, db.Roles.Where(role => roleIds.Contains(role.Id)),
            roleIds.Count, cancellationToken);

    public async Task<bool> CanManageDefinitionAsync(ClaimsPrincipal caller, Role? role, string? desiredName,
        IEnumerable<string> changedPermissions, CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(caller, "roles.manage", cancellationToken);
        if (actor is null || (role is not null && IsProtected(role.Name) && !actor.RoleIds.Contains(role.Id)))
        {
            return false;
        }

        // A protected name belongs to its configured role. Creating or renaming
        // a different role to that name would change who is treated as an admin.
        if (desiredName is not null && IsProtected(desiredName)
            && !string.Equals(role?.Name, desiredName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return changedPermissions.All(actor.Permissions.Contains);
    }

    private async Task<bool> CanDelegateAsync(ClaimsPrincipal caller, string requiredPermission,
        IQueryable<Role> roles, int requestedCount, CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(caller, requiredPermission, cancellationToken);
        if (actor is null)
        {
            return false;
        }

        var requested = await roles.Select(role => new { role.Id, role.Name }).ToListAsync(cancellationToken);
        if (requested.Count != requestedCount || requested.Any(role => IsProtected(role.Name) && !actor.RoleIds.Contains(role.Id)))
        {
            return false;
        }

        var ids = requested.Select(role => role.Id).ToArray();
        var permissions = await db.RolePermissions.Where(grant => ids.Contains(grant.RoleId))
            .Select(grant => grant.Permission.Name).Distinct().ToListAsync(cancellationToken);
        return permissions.All(actor.Permissions.Contains);
    }

    private async Task<ActorGrants?> GetActorAsync(ClaimsPrincipal caller, string requiredPermission, CancellationToken cancellationToken)
    {
        if (!(await authorization.AuthorizeAsync(caller, null, new PermissionRequirement(requiredPermission))).Succeeded
            || !Guid.TryParse(caller.FindFirstValue("sub") ?? caller.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
        {
            return null;
        }

        var heldRoleIds = caller.FindFirstValue("identity.principal_type") == "ServicePrincipal"
            ? db.ServicePrincipalRoles.Where(role => role.ServicePrincipalId == actorId).Select(role => role.RoleId)
            : db.UserRoles.Where(role => role.UserId == actorId).Select(role => role.RoleId);
        var roles = await db.Roles.Where(role => heldRoleIds.Contains(role.Id))
            .Select(role => new { role.Id, Permissions = role.RolePermissions.Select(grant => grant.Permission.Name).ToList() })
            .ToListAsync(cancellationToken);
        var permissions = roles.SelectMany(role => role.Permissions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return permissions.Contains(requiredPermission) ? new ActorGrants(roles.Select(role => role.Id).ToHashSet(), permissions) : null;
    }

    private bool IsProtected(string name) => options.Value.DefaultAdminRoles.Contains(name, StringComparer.OrdinalIgnoreCase);

    private sealed record ActorGrants(HashSet<Guid> RoleIds, HashSet<string> Permissions);
}
