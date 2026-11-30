using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Abstractions.Pagination;
using Identity.Base.Organizations.Domain;

namespace Identity.Base.Organizations.Abstractions;

public interface IOrganizationMembershipService
{
    Task<OrganizationMembership> AddMemberAsync(OrganizationMembershipRequest request, CancellationToken cancellationToken = default);

    Task<OrganizationMembership?> GetMembershipAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OrganizationMembership>> GetMembershipsForUserAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken = default);

    Task<PagedResult<UserOrganizationMembership>> GetMembershipsForUserAsync(Guid userId, Guid? tenantId, PageRequest pageRequest, bool includeArchived, CancellationToken cancellationToken = default);

    Task<OrganizationMemberListResult> GetMembersAsync(OrganizationMemberListRequest request, CancellationToken cancellationToken = default);

    Task<OrganizationMembership> UpdateMembershipAsync(OrganizationMembershipUpdateRequest request, CancellationToken cancellationToken = default);

    /// <summary>Apply only the role changes approved by the callback.</summary>
    Task<OrganizationMembership?> TryUpdateMembershipAsync(OrganizationMembershipUpdateRequest request,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<bool>> authorizeChanges,
        CancellationToken cancellationToken = default) => Task.FromResult<OrganizationMembership?>(null);

    /// <summary>Add the specified roles without replacing existing assignments.</summary>
    Task AddRolesAsync(Guid organizationId, Guid userId, IReadOnlyCollection<Guid> roleIds,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This membership service does not support additive role assignment.");

    /// <summary>Remove membership only if the approved assignments still match at deletion.</summary>
    Task<bool> TryRemoveMemberAsync(Guid organizationId, Guid userId,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<bool>> authorizeRemovals,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task RemoveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
}
