using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Options;
using Microsoft.Extensions.Options;

namespace Identity.Base.Organizations.Services;

public sealed class OrganizationRoleDelegation(
    IOrganizationMembershipService memberships,
    IOrganizationRoleService roles,
    IOrganizationPermissionResolver permissions,
    IOptions<OrganizationRoleOptions> options)
{
    public async Task<bool> CanChangeAsync(Guid organizationId, Guid? actorId, Guid memberId, IEnumerable<Guid>? roleIds,
        CancellationToken cancellationToken)
    {
        if (roleIds is null)
        {
            return true;
        }
        var member = await memberships.GetMembershipAsync(organizationId, memberId, cancellationToken);
        var changed = member?.RoleAssignments.Select(assignment => assignment.RoleId).ToHashSet() ?? [];
        changed.SymmetricExceptWith(roleIds ?? []);
        return await CanAssignAsync(organizationId, actorId, changed, cancellationToken);
    }

    public async Task<bool> CanEditPermissionsAsync(Guid organizationId, Guid? actorId, Guid roleId,
        IEnumerable<string> requestedPermissions, CancellationToken cancellationToken)
    {
        if (!actorId.HasValue)
        {
            return false;
        }

        var current = await roles.GetPermissionsAsync(roleId, organizationId, cancellationToken);
        var role = await roles.GetByIdAsync(roleId, cancellationToken);
        if (role is null)
        {
            return false;
        }
        if (string.Equals(role.Name, options.Value.OwnerRoleName, StringComparison.OrdinalIgnoreCase))
        {
            var membership = await memberships.GetMembershipAsync(organizationId, actorId.Value, cancellationToken);
            if (membership?.RoleAssignments.Any(assignment => assignment.RoleId == roleId) != true)
            {
                return false;
            }
        }

        var desired = requestedPermissions.Select(name => name.Trim()).ToArray();
        if (desired.Any(name => !options.Value.CanGrantPermission(name)))
        {
            throw new ArgumentException("One or more permissions cannot be granted by an organization role.", "permissions");
        }

        var actorPermissions = await permissions.GetOrganizationPermissionsAsync(organizationId, actorId.Value, cancellationToken);
        return !current.Effective.Concat(desired).Except(actorPermissions, StringComparer.OrdinalIgnoreCase).Any();
    }

    public async Task<bool> CanAssignAsync(Guid organizationId, Guid? actorId, IEnumerable<Guid>? roleIds,
        CancellationToken cancellationToken)
    {
        if (!actorId.HasValue)
        {
            return false;
        }

        var membership = await memberships.GetMembershipAsync(organizationId, actorId.Value, cancellationToken);
        if (membership is null)
        {
            return false;
        }

        var held = membership.RoleAssignments.Select(assignment => assignment.RoleId).ToHashSet();
        var actorPermissions = await permissions.GetOrganizationPermissionsAsync(organizationId, actorId.Value, cancellationToken);
        foreach (var id in (roleIds ?? []).Distinct().Where(id => !held.Contains(id)))
        {
            var role = await roles.GetByIdAsync(id, cancellationToken);
            if (role is null || (role.OrganizationId != Guid.Empty && role.OrganizationId != organizationId)
                || string.Equals(role.Name, options.Value.OwnerRoleName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var requested = await roles.GetPermissionsAsync(id, organizationId, cancellationToken);
            if (requested.Effective.Except(actorPermissions, StringComparer.OrdinalIgnoreCase).Any())
            {
                return false;
            }
        }

        return true;
    }
}
