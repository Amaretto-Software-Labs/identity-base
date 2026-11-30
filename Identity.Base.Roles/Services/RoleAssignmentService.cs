using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Identity.Base.Roles.Services;

public sealed class RoleAssignmentService : IRoleAssignmentService
{
    private readonly IRoleDbContext _dbContext;
    private readonly ILogger<RoleAssignmentService> _logger;
    private readonly IRoleSeeder? _roleSeeder;

    public RoleAssignmentService(IRoleDbContext dbContext, ILogger<RoleAssignmentService> logger, IRoleSeeder? roleSeeder = null)
    {
        _dbContext = dbContext;
        _logger = logger;
        _roleSeeder = roleSeeder;
    }

    public async Task AssignRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default)
    {
        await AssignRolesCoreAsync(userId, roleNames, false, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task AddRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default)
    {
        await AssignRolesCoreAsync(userId, roleNames, true, null, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TryAssignRolesAsync(Guid userId, IEnumerable<string> roleNames,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<bool>> authorizeChanges,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizeChanges);
        return AssignRolesCoreAsync(userId, roleNames, false, authorizeChanges, cancellationToken);
    }

    private async Task<bool> AssignRolesCoreAsync(Guid userId, IEnumerable<string> roleNames, bool additionsOnly,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<bool>>? authorizeChanges,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roleNames);

        var desiredRoles = roleNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var roles = await _dbContext.Roles
            .Where(role => desiredRoles.Contains(role.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (roles.Count != desiredRoles.Count)
        {
            if (authorizeChanges is not null)
            {
                return false;
            }

            var missing = desiredRoles.Except(roles.Select(r => r.Name), StringComparer.OrdinalIgnoreCase).ToList();

            if (_roleSeeder is not null && missing.Count > 0)
            {
                await _roleSeeder.SeedAsync(cancellationToken).ConfigureAwait(false);

                roles = await _dbContext.Roles
                    .Where(role => desiredRoles.Contains(role.Name))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            if (roles.Count != desiredRoles.Count)
            {
                var stillMissing = desiredRoles.Except(roles.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
                throw new InvalidOperationException($"Unknown roles: {string.Join(", ", stillMissing)}");
            }
        }

        var existingAssignments = await _dbContext.UserRoles
            .Where(ur => ur.UserId == userId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var desiredIds = roles.Select(role => role.Id).ToHashSet();
        var existingIds = existingAssignments.Select(assignment => assignment.RoleId).ToHashSet();
        var removals = additionsOnly ? [] : existingAssignments.Where(assignment => !desiredIds.Contains(assignment.RoleId)).ToArray();
        var additions = roles.Where(role => !existingIds.Contains(role.Id)).ToArray();

        if (authorizeChanges is not null)
        {
            var changedIds = removals.Select(assignment => assignment.RoleId)
                .Concat(additions.Select(role => role.Id)).ToArray();
            if (!await authorizeChanges(changedIds, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        _dbContext.UserRoles.RemoveRange(removals);
        _dbContext.UserRoles.AddRange(additions.Select(role => new UserRole { UserId = userId, RoleId = role.Id }));
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<string>> GetUserRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var roles = await _dbContext.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(_dbContext.Roles, ur => ur.RoleId, role => role.Id, (_, role) => role.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return roles;
    }

    public async Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var permissions = await _dbContext.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(_dbContext.RolePermissions, ur => ur.RoleId, rp => rp.RoleId, (ur, rp) => rp.PermissionId)
            .Join(_dbContext.Permissions, permissionId => permissionId, permission => permission.Id, (_, permission) => permission.Name)
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return permissions;
    }
}
