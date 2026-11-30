using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Abstractions.Pagination;
using Identity.Base.Data;
using Identity.Base.Identity;
using Identity.Base.Logging;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Domain;
using Identity.Base.Organizations.Infrastructure;
using Identity.Base.Organizations.Services;
using Identity.Base.Organizations.Lifecycle;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Identity.Base.Organizations.Tests.Services;

public class OrganizationInvitationServiceTests
{
    [Fact]
    public async Task CreateAsync_PersistsInvitation_WhenRolesValid()
    {
        // Arrange
        var store = new FakeInvitationStore();
        var (organization, roles) = CreateOrganization();
        var services = CreateServiceHarness(store, organization: organization, roles: roles);

        var roleIds = roles.Select(role => role.Id).ToArray();

        // Act
        var invitation = await services.Service.CreateAsync(
            organization.Id,
            "user@example.com",
            roleIds,
            createdBy: Guid.NewGuid(),
            expiresInHours: 48,
            CancellationToken.None);

        // Assert
        invitation.OrganizationId.ShouldBe(organization.Id);
        invitation.RoleIds.OrderBy(id => id).ToArray().ShouldBe(roleIds.OrderBy(id => id).ToArray());
        var storedRecord = store.Created.ShouldHaveSingleItem();
        storedRecord.Code.ShouldBe(invitation.Code);
    }

    [Fact]
    public async Task CreateAsync_Throws_WhenActiveInvitationExists()
    {
        // Arrange
        var store = new FakeInvitationStore();
        var (organization, roles) = CreateOrganization();
        var services = CreateServiceHarness(store, organization: organization, roles: roles);

        await services.Service.CreateAsync(
            organization.Id,
            "user@example.com",
            Array.Empty<Guid>(),
            createdBy: null,
            expiresInHours: null,
            CancellationToken.None);

        // Act
        Func<Task> act = () => services.Service.CreateAsync(
            organization.Id,
            "user@example.com",
            Array.Empty<Guid>(),
            createdBy: null,
            expiresInHours: null,
            CancellationToken.None);

        // Assert
        await Should.ThrowAsync<OrganizationInvitationAlreadyExistsException>(act);
    }

    [Fact]
    public async Task AcceptAsync_AddsMembership_ForNewUser()
    {
        // Arrange
        var store = new FakeInvitationStore();
        var membershipService = new FakeMembershipService();
        var (organization, roles) = CreateOrganization();
        var harness = CreateServiceHarness(
            store,
            organization: organization,
            roles: roles,
            membershipService: membershipService);

        var invitation = await harness.Service.CreateAsync(
            organization.Id,
            "user@example.com",
            Array.Empty<Guid>(),
            createdBy: null,
            expiresInHours: null,
            CancellationToken.None);

        var user = new ApplicationUser { EmailConfirmed = true, Email = "user@example.com" };

        // Act
        var acceptance = await harness.Service.AcceptAsync(invitation.Code, user, CancellationToken.None);

        // Assert
        acceptance.ShouldNotBeNull();
        acceptance!.OrganizationId.ShouldBe(organization.Id);
        acceptance.WasExistingMember.ShouldBeFalse();
        membershipService.AddedMembershipRequest.ShouldNotBeNull();
        membershipService.AddedRoleIds.ShouldBeNull();
    }

    [Fact]
    public async Task AcceptAsync_RequestsOnlyInvitedRoles_ForExistingMember()
    {
        var (organization, roles) = CreateOrganization();
        var user = new ApplicationUser { Id = Guid.NewGuid(), EmailConfirmed = true, Email = "existing@example.com" };
        var membership = new OrganizationMembership { OrganizationId = organization.Id, UserId = user.Id };
        membership.RoleAssignments.Add(new OrganizationRoleAssignment { RoleId = roles[0].Id });
        var membershipService = new FakeMembershipService { ExistingMembership = membership };
        var harness = CreateServiceHarness(organization: organization, roles: roles, membershipService: membershipService);
        var invitation = await harness.Service.CreateAsync(organization.Id, user.Email, [roles[1].Id], null, null);

        var acceptance = await harness.Service.AcceptAsync(invitation.Code, user);

        acceptance.ShouldNotBeNull().WasExistingMember.ShouldBeTrue();
        membershipService.AddedMembershipRequest.ShouldBeNull();
        membershipService.AddedRoleIds.ShouldBe([roles[1].Id]);
    }

    [Fact]
    public async Task AcceptAsync_PreservesConcurrentRoleGrantAndRevocation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<OrganizationDbContext>().UseSqlite(connection).Options;
        await using var setup = new OrganizationDbContext(options);
        await setup.Database.EnsureCreatedAsync();
        var (organization, roles) = CreateOrganization();
        var revoked = roles[0];
        var invited = roles[1];
        var concurrent = new OrganizationRole { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Concurrent" };
        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = "member@example.com", EmailConfirmed = true };
        setup.Organizations.Add(organization);
        setup.OrganizationRoles.AddRange(revoked, invited, concurrent);
        setup.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = organization.Id, UserId = user.Id });
        setup.OrganizationRoleAssignments.Add(new OrganizationRoleAssignment { OrganizationId = organization.Id, UserId = user.Id, RoleId = revoked.Id });
        await setup.SaveChangesAsync();

        var pendingChange = new BeforeConsumeTransaction(async token =>
        {
            await using var writer = new OrganizationDbContext(options);
            var oldGrant = await writer.OrganizationRoleAssignments.SingleAsync(row => row.RoleId == revoked.Id, token);
            writer.OrganizationRoleAssignments.Remove(oldGrant);
            writer.OrganizationRoleAssignments.Add(new OrganizationRoleAssignment { OrganizationId = organization.Id, UserId = user.Id, RoleId = concurrent.Id });
            await writer.SaveChangesAsync(token);
        });
        var acceptingOptions = new DbContextOptionsBuilder<OrganizationDbContext>().UseSqlite(connection)
            .AddInterceptors(pendingChange).Options;
        await using var accepting = new OrganizationDbContext(acceptingOptions);
        await using var app = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new OrganizationInvitationService(new OrganizationInvitationStore(accepting), new FakeOrganizationService(organization),
            new OrganizationMembershipService(accepting, app), new FakeOrganizationRoleService(roles),
            NullLogger<OrganizationInvitationService>.Instance, new PassThroughSanitizer(), NullOrganizationLifecycleDispatcher.Instance);
        var invitation = await service.CreateAsync(organization.Id, user.Email, [invited.Id], null, null);
        pendingChange.Armed = true;

        var acceptance = await service.AcceptAsync(invitation.Code, user);

        pendingChange.Armed.ShouldBeFalse();
        acceptance.ShouldNotBeNull().WasExistingMember.ShouldBeTrue();
        var finalRoles = await setup.OrganizationRoleAssignments.Where(row => row.UserId == user.Id).Select(row => row.RoleId).ToListAsync();
        finalRoles.Order().ShouldBe(new[] { invited.Id, concurrent.Id }.Order());
        (await setup.OrganizationInvitations.AnyAsync(row => row.Code == invitation.Code)).ShouldBeFalse();
    }

    private sealed class BeforeConsumeTransaction(Func<CancellationToken, Task> applyConcurrentChange) : DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                await applyConcurrentChange(cancellationToken);
            }

            return result;
        }
    }

    private static (Organization Organization, List<OrganizationRole> Roles) CreateOrganization(Guid? organizationId = null)
    {
        var organization = new Organization
        {
            Id = organizationId ?? Guid.NewGuid(),
            Slug = "org",
            DisplayName = "Organization",
            TenantId = Guid.Empty
        };

        var roles = new List<OrganizationRole>
        {
            new()
            {
                Id = Guid.NewGuid(),
                OrganizationId = organization.Id,
                TenantId = Guid.Empty,
                Name = "RoleA",
                CreatedAtUtc = DateTimeOffset.UtcNow
            },
            new()
            {
                Id = Guid.NewGuid(),
                OrganizationId = organization.Id,
                TenantId = Guid.Empty,
                Name = "RoleB",
                CreatedAtUtc = DateTimeOffset.UtcNow
            }
        };

        return (organization, roles);
    }

    private static (OrganizationInvitationService Service, FakeInvitationStore Store) CreateServiceHarness(
        FakeInvitationStore? store = null,
        Organization? organization = null,
        IEnumerable<OrganizationRole>? roles = null,
        FakeMembershipService? membershipService = null)
    {
        store ??= new FakeInvitationStore();
        organization ??= CreateOrganization().Organization;
        roles ??= Enumerable.Empty<OrganizationRole>();
        membershipService ??= new FakeMembershipService();

        var organizationService = new FakeOrganizationService(organization);
        var roleService = new FakeOrganizationRoleService(roles.ToList());
        var logger = NullLogger<OrganizationInvitationService>.Instance;
        var sanitizer = new PassThroughSanitizer();

        var service = new OrganizationInvitationService(
            store,
            organizationService,
            membershipService,
            roleService,
            logger,
            sanitizer,
            NullOrganizationLifecycleDispatcher.Instance);

        return (service, store);
    }

    private sealed class FakeInvitationStore : IOrganizationInvitationStore
    {
        private readonly Dictionary<Guid, OrganizationInvitationRecord> _records = new();

        public List<OrganizationInvitationRecord> Created { get; } = new();

        public Task<OrganizationInvitationRecord> CreateAsync(OrganizationInvitationRecord invitation, CancellationToken cancellationToken = default)
        {
            _records[invitation.Code] = invitation;
            Created.Add(invitation);
            return Task.FromResult(invitation);
        }

        public Task<IReadOnlyCollection<OrganizationInvitationRecord>> ListAsync(Guid organizationId, CancellationToken cancellationToken = default)
        {
            var items = _records.Values
                .Where(record => record.OrganizationId == organizationId && record.ExpiresAtUtc > DateTimeOffset.UtcNow)
                .ToList();
            return Task.FromResult<IReadOnlyCollection<OrganizationInvitationRecord>>(items);
        }

        public Task<PagedResult<OrganizationInvitationRecord>> ListAsync(
            Guid organizationId,
            PageRequest pageRequest,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(pageRequest);

            var normalized = pageRequest.WithDefaults();
            var items = _records.Values
                .Where(record => record.OrganizationId == organizationId && record.ExpiresAtUtc > DateTimeOffset.UtcNow)
                .OrderBy(record => record.ExpiresAtUtc)
                .ToList();

            var total = items.Count;
            if (total == 0)
            {
                return Task.FromResult(PagedResult<OrganizationInvitationRecord>.Empty(normalized.Page, normalized.PageSize));
            }

            var paged = items
                .Skip(normalized.GetSkip())
                .Take(normalized.PageSize)
                .ToList();

            return Task.FromResult(new PagedResult<OrganizationInvitationRecord>(normalized.Page, normalized.PageSize, total, paged));
        }

        public Task<OrganizationInvitationRecord?> FindAsync(Guid code, CancellationToken cancellationToken = default)
        {
            _records.TryGetValue(code, out var record);
            return Task.FromResult(record);
        }

        public async Task<bool> TryConsumeAsync(Guid code, Func<CancellationToken, Task> onConsumed, CancellationToken cancellationToken)
        {
            if (!_records.Remove(code))
            {
                return false;
            }
            await onConsumed(cancellationToken);
            return true;
        }

        public Task RemoveAsync(Guid code, CancellationToken cancellationToken = default)
        {
            _records.Remove(code);
            return Task.CompletedTask;
        }

        public Task<bool> HasActiveInvitationAsync(Guid organizationId, string normalizedEmail, CancellationToken cancellationToken = default)
        {
            var exists = _records.Values.Any(record =>
                record.OrganizationId == organizationId &&
                string.Equals(record.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));

            return Task.FromResult(exists);
        }
    }

    private sealed class FakeOrganizationService : IOrganizationService
    {
        private readonly Organization _organization;

        public FakeOrganizationService(Organization organization)
        {
            _organization = organization;
        }

        public Task<Organization?> GetByIdAsync(Guid organizationId, CancellationToken cancellationToken = default)
            => Task.FromResult(_organization.Id == organizationId ? _organization : null);

        public Task<Organization> CreateAsync(OrganizationCreateRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<Organization?> GetBySlugAsync(Guid? tenantId, string slug, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<Organization>> ListAsync(Guid? tenantId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<PagedResult<Organization>> ListAsync(Guid? tenantId, PageRequest pageRequest, OrganizationStatus? status = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<Organization> UpdateAsync(Guid organizationId, OrganizationUpdateRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ArchiveAsync(Guid organizationId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class FakeOrganizationRoleService : IOrganizationRoleService
    {
        private readonly List<OrganizationRole> _roles;

        public FakeOrganizationRoleService(List<OrganizationRole> roles)
        {
            _roles = roles;
        }

        public Task<IReadOnlyList<OrganizationRole>> ListAsync(Guid? tenantId, Guid? organizationId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OrganizationRole>>(_roles);

        public Task<PagedResult<OrganizationRole>> ListAsync(Guid? tenantId, Guid? organizationId, PageRequest pageRequest, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(pageRequest);
            var normalized = pageRequest.WithDefaults();
            var total = _roles.Count;
            var paged = _roles
                .Skip(normalized.GetSkip())
                .Take(normalized.PageSize)
                .ToList();

            return Task.FromResult(new PagedResult<OrganizationRole>(normalized.Page, normalized.PageSize, total, paged));
        }

        public Task<OrganizationRole> CreateAsync(OrganizationRoleCreateRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OrganizationRole?> GetByIdAsync(Guid roleId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task DeleteAsync(Guid roleId, Guid organizationId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OrganizationRolePermissionSet> GetPermissionsAsync(Guid roleId, Guid organizationId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task UpdatePermissionsAsync(Guid roleId, Guid organizationId, IEnumerable<string> permissions, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class FakeMembershipService : IOrganizationMembershipService
    {
        public OrganizationMembership? ExistingMembership { get; set; }
        public OrganizationMembershipRequest? AddedMembershipRequest { get; private set; }
        public IReadOnlyCollection<Guid>? AddedRoleIds { get; private set; }

        public Task<OrganizationMembership> AddMemberAsync(OrganizationMembershipRequest request, CancellationToken cancellationToken = default)
        {
            AddedMembershipRequest = request;

            var membership = new OrganizationMembership
            {
                OrganizationId = request.OrganizationId,
                UserId = request.UserId,
                TenantId = request.TenantId ?? Guid.Empty,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            if (request.RoleIds is not null)
            {
                foreach (var roleId in request.RoleIds)
                {
                    membership.RoleAssignments.Add(new OrganizationRoleAssignment
                    {
                        OrganizationId = request.OrganizationId,
                        UserId = request.UserId,
                        RoleId = roleId,
                        CreatedAtUtc = DateTimeOffset.UtcNow
                    });
                }
            }

            return Task.FromResult(membership);
        }

        public Task<OrganizationMembership?> GetMembershipAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(ExistingMembership);
        }

        public Task AddRolesAsync(Guid organizationId, Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default)
        {
            AddedRoleIds = roleIds;
            return Task.CompletedTask;
        }

        public Task<OrganizationMembership> UpdateMembershipAsync(OrganizationMembershipUpdateRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task RemoveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<OrganizationMembership>> GetMembershipsForUserAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<PagedResult<UserOrganizationMembership>> GetMembershipsForUserAsync(Guid userId, Guid? tenantId, PageRequest pageRequest, bool includeArchived, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OrganizationMemberListResult> GetMembersAsync(OrganizationMemberListRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class PassThroughSanitizer : ILogSanitizer
    {
        public string? RedactEmail(string? value) => value;

        public string? RedactPhoneNumber(string? value) => value;

        public string RedactToken(string? value) => value ?? string.Empty;
    }
}
