using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Identity;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Identity.Base.Roles.Options;
using Identity.Base.Roles.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Identity.Base.Roles.Services;

public sealed class RoleSeeder : IRoleSeeder
{
    private readonly IRoleDbContext _dbContext;
    private readonly RoleConfigurationOptions _roleOptions;
    private readonly PermissionCatalogOptions _permissionOptions;
    private readonly ILogger<RoleSeeder> _logger;
    private readonly IdentityBaseSeedCallbacks _seedCallbacks;
    private readonly IServiceProvider _serviceProvider;

    public RoleSeeder(
        IRoleDbContext dbContext,
        IOptions<RoleConfigurationOptions> roleOptions,
        IOptions<PermissionCatalogOptions> permissionOptions,
        ILogger<RoleSeeder> logger,
        IdentityBaseSeedCallbacks seedCallbacks,
        IServiceProvider serviceProvider)
    {
        _dbContext = dbContext;
        _roleOptions = roleOptions.Value;
        _permissionOptions = permissionOptions.Value;
        _logger = logger;
        _seedCallbacks = seedCallbacks;
        _serviceProvider = serviceProvider;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
        {
            await SeedInternalAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteCallbacksAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var strategy = _dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await SeedInternalAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);

        await ExecuteCallbacksAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SeedInternalAsync(CancellationToken cancellationToken)
    {
        var permissionEntities = await _dbContext.Permissions
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var roleEntities = await _dbContext.Roles
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var existingPermissions = new Dictionary<string, Permission>(StringComparer.OrdinalIgnoreCase);
        var existingPermissionsExact = new Dictionary<string, Permission>(StringComparer.Ordinal);
        var permissionsById = new Dictionary<Guid, Permission>();

        foreach (var permission in permissionEntities)
        {
            permissionsById[permission.Id] = permission;

            if (existingPermissions.TryAdd(permission.Name, permission))
            {
            }

            existingPermissionsExact.TryAdd(permission.Name, permission);
        }

        foreach (var permissionDefinition in _permissionOptions.Definitions)
        {
            var defName = permissionDefinition.Name?.Trim();
            if (string.IsNullOrWhiteSpace(defName))
            {
                continue;
            }

            if (!PermissionNameRules.IsValid(defName))
            {
                _logger.LogWarning(
                    "Permission definition {Permission} uses a legacy or non-canonical identifier. {Message}",
                    defName,
                    PermissionNameRules.ValidationMessage);
            }

            if (existingPermissionsExact.TryGetValue(defName, out var exactPermission))
            {
                if (!string.Equals(exactPermission.Description, permissionDefinition.Description, StringComparison.Ordinal))
                {
                    exactPermission.Description = permissionDefinition.Description;
                }

                continue;
            }

            if (existingPermissions.TryGetValue(defName, out var existingPermission))
            {
                existingPermissionsExact.Remove(existingPermission.Name);
                existingPermission.Name = defName;
                existingPermissionsExact[existingPermission.Name] = existingPermission;

                if (!string.Equals(existingPermission.Description, permissionDefinition.Description, StringComparison.Ordinal))
                {
                    existingPermission.Description = permissionDefinition.Description;
                }

                continue;
            }

            var permission = new Permission
            {
                Name = defName,
                Description = permissionDefinition.Description?.Trim()
            };

            _dbContext.Permissions.Add(permission);
            existingPermissions[permission.Name] = permission;
            existingPermissionsExact[permission.Name] = permission;
            permissionsById[permission.Id] = permission;
        }

        var existingRoles = new Dictionary<string, Role>(StringComparer.OrdinalIgnoreCase);
        foreach (var roleEntity in roleEntities)
        {
            existingRoles.TryAdd(roleEntity.Name, roleEntity);
        }

        var configuredRoleNames = _roleOptions.Definitions
            .Select(roleDefinition => roleDefinition.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingRoleIds = roleEntities
            .Where(role => configuredRoleNames.Contains(role.Name))
            .Select(role => role.Id)
            .ToHashSet();

        var existingRolePermissions = existingRoleIds.Count == 0
            ? new List<RolePermission>()
            : await _dbContext.RolePermissions
                .Where(rolePermission => existingRoleIds.Contains(rolePermission.RoleId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        var existingRolePermissionsByRoleId = existingRolePermissions
            .GroupBy(rolePermission => rolePermission.RoleId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var roleDefinition in _roleOptions.Definitions)
        {
            var changed = false;
            if (!existingRoles.TryGetValue(roleDefinition.Name, out var role))
            {
                role = new Role
                {
                    Name = roleDefinition.Name,
                    Description = roleDefinition.Description,
                    IsSystemRole = roleDefinition.IsSystemRole,
                };

                _dbContext.Roles.Add(role);
                existingRoles[role.Name] = role;
            }
            else
            {
                changed = role.Description != roleDefinition.Description || role.IsSystemRole != roleDefinition.IsSystemRole;
                role.Description = roleDefinition.Description;
                role.IsSystemRole = roleDefinition.IsSystemRole;
            }

            if (!existingRolePermissionsByRoleId.TryGetValue(role.Id, out var rolePermissions))
            {
                rolePermissions = new List<RolePermission>();
                existingRolePermissionsByRoleId[role.Id] = rolePermissions;
            }

            var desiredPermissions = roleDefinition.Permissions
                .Where(permission => !string.IsNullOrWhiteSpace(permission))
                .Select(permission => permission.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var rolePermission in rolePermissions.ToList())
            {
                if (!permissionsById.TryGetValue(rolePermission.PermissionId, out var permission))
                {
                    continue;
                }

                if (!desiredPermissions.Contains(permission.Name))
                {
                    _dbContext.RolePermissions.Remove(rolePermission);
                    rolePermissions.Remove(rolePermission);
                    changed = true;
                }
            }

            var assignedPermissionIds = rolePermissions
                .Select(rolePermission => rolePermission.PermissionId)
                .ToHashSet();

            foreach (var permissionName in desiredPermissions)
            {
                if (!PermissionNameRules.IsValid(permissionName))
                {
                    _logger.LogWarning(
                        "Role {Role} references legacy or non-canonical permission {Permission}. {Message}",
                        roleDefinition.Name,
                        permissionName,
                        PermissionNameRules.ValidationMessage);
                }

                if (!existingPermissions.TryGetValue(permissionName, out var permission))
                {
                    _logger.LogWarning("Permission {Permission} referenced by role {Role} but not defined.", permissionName, roleDefinition.Name);
                    continue;
                }

                if (assignedPermissionIds.Add(permission.Id))
                {
                    var rolePermission = new RolePermission
                    {
                        RoleId = role.Id,
                        PermissionId = permission.Id
                    };

                    _dbContext.RolePermissions.Add(rolePermission);
                    rolePermissions.Add(rolePermission);
                    changed = true;
                }
            }

            if (changed && existingRoleIds.Contains(role.Id))
            {
                role.ConcurrencyStamp = Guid.NewGuid().ToString("N");
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteCallbacksAsync(CancellationToken cancellationToken)
    {
        foreach (var callback in _seedCallbacks.RoleSeedCallbacks)
        {
            await callback(_serviceProvider, cancellationToken).ConfigureAwait(false);
        }
    }
}
