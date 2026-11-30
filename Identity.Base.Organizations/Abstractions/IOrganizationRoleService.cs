using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Abstractions.Pagination;
using Identity.Base.Organizations.Domain;

namespace Identity.Base.Organizations.Abstractions;

public interface IOrganizationRoleService
{
    Task<OrganizationRole> CreateAsync(OrganizationRoleCreateRequest request, CancellationToken cancellationToken = default);

    Task<OrganizationRole?> GetByIdAsync(Guid roleId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OrganizationRole>> ListAsync(Guid? tenantId, Guid? organizationId, CancellationToken cancellationToken = default);

    Task<PagedResult<OrganizationRole>> ListAsync(
        Guid? tenantId,
        Guid? organizationId,
        PageRequest pageRequest,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid roleId, Guid organizationId, CancellationToken cancellationToken = default);

    Task<OrganizationRolePermissionSet> GetPermissionsAsync(Guid roleId, Guid organizationId, CancellationToken cancellationToken = default);

    Task UpdatePermissionsAsync(Guid roleId, Guid organizationId, IEnumerable<string> permissions, CancellationToken cancellationToken = default);

    /// <summary>Authorize deletion against the role and its grants in the same transaction.</summary>
    Task<bool> TryDeleteAsync(Guid roleId, Guid organizationId, Func<CancellationToken, Task<bool>> authorize,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>Capture the permission changes before checking whether the caller can apply them.</summary>
    Task<bool> TryUpdatePermissionsAsync(Guid roleId, Guid organizationId, IEnumerable<string> permissions,
        Func<CancellationToken, Task<bool>> authorize, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
