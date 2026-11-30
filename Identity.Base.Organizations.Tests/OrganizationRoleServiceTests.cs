using System.Linq;
using Shouldly;
using Identity.Base.Data;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Authorization;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Domain;
using Identity.Base.Organizations.Options;
using Identity.Base.Organizations.Services;
using Identity.Base.Roles;
using Identity.Base.Roles.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Identity.Base.Organizations.Tests;

public class OrganizationRoleServiceTests
{
    [Fact]
    public async Task CreateAsync_PersistsRole()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();
        var service = CreateService(context, roleContext);

        var role = await service.CreateAsync(new OrganizationRoleCreateRequest
        {
            OrganizationId = organization.Id,
            Name = "Manager"
        });

        role.OrganizationId.ShouldBe(organization.Id);
        role.Name.ShouldBe("Manager");
        var now = DateTimeOffset.UtcNow;
        role.CreatedAtUtc.ShouldBeInRange(now - TimeSpan.FromSeconds(5), now + TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ListAsync_ReturnsRolesForOrganization()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();
        var service = CreateService(context, roleContext);

        await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Owner" });
        await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = null, Name = "Shared" });

        var roles = await service.ListAsync(null, organization.Id);
        roles.Count.ShouldBe(2);
    }

    [Fact]
    public async Task DeleteAsync_RemovesRole()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();
        var service = CreateService(context, roleContext);

        var role = await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Temp" });
        await service.DeleteAsync(role.Id, organization.Id);

        (await context.OrganizationRoles.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteAsync_DoesNotDeleteRoleFromAnotherOrganization()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();
        var otherOrganization = new Organization
        {
            Id = Guid.NewGuid(),
            Slug = "other-org",
            DisplayName = "Other Org"
        };
        context.Organizations.Add(otherOrganization);
        await context.SaveChangesAsync();
        var service = CreateService(context, roleContext);
        var otherRole = await service.CreateAsync(new OrganizationRoleCreateRequest
        {
            OrganizationId = otherOrganization.Id,
            Name = "Other Manager"
        });

        await service.DeleteAsync(otherRole.Id, organization.Id);

        (await context.OrganizationRoles.AnyAsync(role => role.Id == otherRole.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task GetPermissionsAsync_ReturnsExplicitAndInherited()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();

        var readPermission = new Permission { Name = UserOrganizationPermissions.OrganizationRolesRead };
        var managePermission = new Permission { Name = UserOrganizationPermissions.OrganizationRolesManage };
        roleContext.Permissions.AddRange(readPermission, managePermission);
        await roleContext.SaveChangesAsync();

        var role = new OrganizationRole
        {
            Id = Guid.NewGuid(),
            Name = "OrgManager",
            IsSystemRole = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

        context.OrganizationRoles.Add(role);
        await context.SaveChangesAsync();

        context.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(),
            RoleId = role.Id,
            PermissionId = readPermission.Id,
            OrganizationId = role.OrganizationId,
            TenantId = Guid.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });

        context.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(),
            RoleId = role.Id,
            PermissionId = managePermission.Id,
            OrganizationId = organization.Id,
            TenantId = organization.TenantId,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });

        await context.SaveChangesAsync();

        var service = CreateService(context, roleContext);
        var permissions = await service.GetPermissionsAsync(role.Id, organization.Id);

        permissions.Effective.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            UserOrganizationPermissions.OrganizationRolesManage,
            UserOrganizationPermissions.OrganizationRolesRead,
        }.OrderBy(x => x).ToArray());

        permissions.Explicit.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            UserOrganizationPermissions.OrganizationRolesManage,
        }.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task GetPermissionsAsync_RejectsRoleFromAnotherOrganization()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();
        var otherOrganization = new Organization
        {
            Id = Guid.NewGuid(),
            Slug = "foreign-org",
            DisplayName = "Foreign Org"
        };
        var foreignRole = new OrganizationRole
        {
            Id = Guid.NewGuid(),
            OrganizationId = otherOrganization.Id,
            Name = "Foreign Manager",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.AddRange(otherOrganization, foreignRole);
        await context.SaveChangesAsync();

        var service = CreateService(context, roleContext);

        var exception = await Should.ThrowAsync<KeyNotFoundException>(
            () => service.GetPermissionsAsync(foreignRole.Id, organization.Id));
        exception.Message.ShouldContain("was not found");
    }

    [Fact]
    public async Task UpdatePermissionsAsync_RejectsMixedGrantWithoutChangingStoredPermissions()
    {
        await using var context = CreateContext(out var organization);
        await using var catalog = CreateRoleContext();
        var service = CreateService(context, catalog);
        var role = await service.CreateAsync(new OrganizationRoleCreateRequest
        {
            OrganizationId = organization.Id,
            Name = "Team lead"
        });
        var memberRead = UserOrganizationPermissions.OrganizationMembersRead;
        catalog.Permissions.AddRange(new Permission { Name = memberRead }, new Permission { Name = "identity.admin" });
        await catalog.SaveChangesAsync();
        await service.UpdatePermissionsAsync(role.Id, organization.Id, [memberRead]);

        await Should.ThrowAsync<ArgumentException>(() =>
            service.UpdatePermissionsAsync(role.Id, organization.Id, [memberRead, "identity.admin"]));

        (await service.GetPermissionsAsync(role.Id, organization.Id)).Explicit.ShouldBe([memberRead]);
    }

    [Fact]
    public async Task ReservedGrantIsNeitherWritableNorVisibleOnOrganizationRoles()
    {
        await using var db = CreateContext(out var organization);
        await using var catalog = CreateRoleContext();
        var service = CreateService(db, catalog, "identity.admin");
        var role = await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Owner" });
        var reserved = new Permission { Name = "Identity.Admin" };
        catalog.Permissions.Add(reserved);
        await catalog.SaveChangesAsync();

        await Should.ThrowAsync<ArgumentException>(() =>
            service.UpdatePermissionsAsync(role.Id, organization.Id, [reserved.Name]));
        db.OrganizationRolePermissions.ShouldBeEmpty();

        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, RoleId = role.Id, PermissionId = reserved.Id
        });
        await db.SaveChangesAsync();
        var permissions = await service.GetPermissionsAsync(role.Id, organization.Id);
        permissions.Explicit.ShouldBeEmpty();
        permissions.Effective.ShouldBeEmpty();
        db.OrganizationRolePermissions.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task DelegatedPermissionUpdate_PreservesGrantAddedDuringAuthorization()
    {
        await using var db = CreateContext(out var organization);
        await using var catalog = CreateRoleContext();
        var service = CreateService(db, catalog);
        var role = await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Operator" });
        var read = new Permission { Name = UserOrganizationPermissions.OrganizationMembersRead };
        var manage = new Permission { Name = UserOrganizationPermissions.OrganizationMembersManage };
        catalog.Permissions.AddRange(read, manage);
        await catalog.SaveChangesAsync();
        await service.UpdatePermissionsAsync(role.Id, organization.Id, [read.Name]);

        var applied = await service.TryUpdatePermissionsAsync(role.Id, organization.Id, [], async token =>
        {
            db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                Id = Guid.NewGuid(), OrganizationId = organization.Id, RoleId = role.Id, PermissionId = manage.Id
            });
            await db.SaveChangesAsync(token);
            return true;
        });

        applied.ShouldBeTrue();
        (await service.GetPermissionsAsync(role.Id, organization.Id)).Explicit.ShouldBe([manage.Name]);
    }

    [Fact]
    public async Task InMemoryDelegatedDeletion_SerializesPermissionWritesAndRemovesStoredGrants()
    {
        var dbOptions = new DbContextOptionsBuilder<OrganizationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var deletingDb = new OrganizationDbContext(dbOptions);
        await using var editingDb = new OrganizationDbContext(dbOptions);
        await using var catalog = CreateRoleContext();
        var organization = new Organization { Id = Guid.NewGuid(), Slug = "delete-test", DisplayName = "Delete test" };
        editingDb.Organizations.Add(organization);
        await editingDb.SaveChangesAsync();
        var editor = CreateService(editingDb, catalog);
        var role = await editor.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Operator" });
        var read = UserOrganizationPermissions.OrganizationMembersRead;
        var manage = UserOrganizationPermissions.OrganizationMembersManage;
        catalog.Permissions.AddRange(new Permission { Name = read }, new Permission { Name = manage });
        await catalog.SaveChangesAsync();
        await editor.UpdatePermissionsAsync(role.Id, organization.Id, [read]);

        var deleter = CreateService(deletingDb, catalog);
        var refused = await deleter.TryDeleteAsync(role.Id, organization.Id, _ => Task.FromResult(false));
        refused.ShouldBeFalse();
        (await editor.GetPermissionsAsync(role.Id, organization.Id)).Explicit.ShouldBe([read]);

        await using var membershipDb = new OrganizationDbContext(dbOptions);
        await using var appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var memberships = new OrganizationMembershipService(membershipDb, appDb);
        Task? pendingWrite = null;
        Task? pendingAssignment = null;
        var removed = await deleter.TryDeleteAsync(role.Id, organization.Id, async token =>
        {
            (await deleter.GetPermissionsAsync(role.Id, organization.Id, token)).Explicit.ShouldBe([read]);
            pendingWrite = editor.UpdatePermissionsAsync(role.Id, organization.Id, [read, manage], token);
            pendingAssignment = memberships.AddMemberAsync(new OrganizationMembershipRequest
            {
                OrganizationId = organization.Id, UserId = Guid.NewGuid(), RoleIds = [role.Id]
            }, token);
            pendingWrite.IsCompleted.ShouldBeFalse();
            pendingAssignment.IsCompleted.ShouldBeFalse();
            return true;
        });

        removed.ShouldBeTrue();
        await Should.ThrowAsync<KeyNotFoundException>(() => pendingWrite!.WaitAsync(TimeSpan.FromSeconds(5)));
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => pendingAssignment!.WaitAsync(TimeSpan.FromSeconds(5)));
        (await editingDb.OrganizationRoleAssignments.AsNoTracking().AnyAsync(item => item.RoleId == role.Id)).ShouldBeFalse();
        (await editingDb.OrganizationRoles.AsNoTracking().AnyAsync(item => item.Id == role.Id)).ShouldBeFalse();
        (await editingDb.OrganizationRolePermissions.AsNoTracking().AnyAsync(item => item.RoleId == role.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task DelegatedRoleDeletion_AuthorizesInsideSerializableTransaction()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new OrganizationDbContext(new DbContextOptionsBuilder<OrganizationDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var organization = new Organization { Id = Guid.NewGuid(), Slug = "role-test", DisplayName = "Test" };
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        await using var catalog = CreateRoleContext();
        var service = CreateService(db, catalog);
        var role = await service.CreateAsync(new OrganizationRoleCreateRequest { OrganizationId = organization.Id, Name = "Operator" });

        var deleted = await service.TryDeleteAsync(role.Id, organization.Id, token =>
        {
            db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel.ShouldBe(System.Data.IsolationLevel.Serializable);
            return Task.FromResult(false);
        });

        deleted.ShouldBeFalse();
        (await service.GetByIdAsync(role.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task UpdatePermissionsAsync_ReplacesExplicitAssignments()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();

        var readPermission = new Permission { Name = UserOrganizationPermissions.OrganizationRolesRead };
        var managePermission = new Permission { Name = UserOrganizationPermissions.OrganizationRolesManage };
        var auditPermission = new Permission { Name = "user.organizations.roles.audit" };
        roleContext.Permissions.AddRange(readPermission, managePermission, auditPermission);
        await roleContext.SaveChangesAsync();

        var role = new OrganizationRole
        {
            Id = Guid.NewGuid(),
            Name = "OrgOwner",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            IsSystemRole = true,
        };

        context.OrganizationRoles.Add(role);
        await context.SaveChangesAsync();

        context.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(),
            RoleId = role.Id,
            PermissionId = readPermission.Id,
            OrganizationId = role.OrganizationId,
            TenantId = Guid.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });

        context.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(),
            RoleId = role.Id,
            PermissionId = managePermission.Id,
            OrganizationId = organization.Id,
            TenantId = organization.TenantId,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });

        await context.SaveChangesAsync();

        var service = CreateService(context, roleContext, "user.organizations.roles.audit");

        await service.UpdatePermissionsAsync(role.Id, organization.Id, new[] { UserOrganizationPermissions.OrganizationRolesManage, "user.organizations.roles.audit" });

        var afterUpdate = await service.GetPermissionsAsync(role.Id, organization.Id);

        afterUpdate.Effective.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            "user.organizations.roles.audit",
            UserOrganizationPermissions.OrganizationRolesManage,
            UserOrganizationPermissions.OrganizationRolesRead,
        }.OrderBy(x => x).ToArray());

        afterUpdate.Explicit.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            "user.organizations.roles.audit",
            UserOrganizationPermissions.OrganizationRolesManage,
        }.OrderBy(x => x).ToArray());

        await service.UpdatePermissionsAsync(role.Id, organization.Id, new[] { "user.organizations.roles.audit" });

        var afterRemoval = await service.GetPermissionsAsync(role.Id, organization.Id);

        afterRemoval.Effective.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            "user.organizations.roles.audit",
            UserOrganizationPermissions.OrganizationRolesRead,
        }.OrderBy(x => x).ToArray());

        afterRemoval.Explicit.OrderBy(x => x).ToArray().ShouldBe(new[]
        {
            "user.organizations.roles.audit",
        }.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task UpdatePermissionsAsync_RejectsCatalogPermissionOutsideOrganizationAllowlist()
    {
        await using var context = CreateContext(out var organization);
        await using var roleContext = CreateRoleContext();

        var legacyPermission = new Permission { Name = "Reports Read" };
        roleContext.Permissions.Add(legacyPermission);
        await roleContext.SaveChangesAsync();

        var role = new OrganizationRole
        {
            Id = Guid.NewGuid(),
            Name = "OrgOwner",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            IsSystemRole = true,
        };

        context.OrganizationRoles.Add(role);
        await context.SaveChangesAsync();

        var service = CreateService(context, roleContext);

        await Should.ThrowAsync<ArgumentException>(() =>
            service.UpdatePermissionsAsync(role.Id, organization.Id, ["Reports Read"]));

        var permissions = await service.GetPermissionsAsync(role.Id, organization.Id);
        permissions.Explicit.ShouldBeEmpty();
    }

    private static OrganizationDbContext CreateContext(out Organization organization)
    {
        var options = new DbContextOptionsBuilder<OrganizationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var context = new OrganizationDbContext(options);

        organization = new Organization
        {
            Id = Guid.NewGuid(),
            Slug = "org",
            DisplayName = "Org"
        };

        context.Organizations.Add(organization);
        context.SaveChanges();
        return context;
    }

    private static IdentityRolesDbContext CreateRoleContext()
    {
        var options = new DbContextOptionsBuilder<IdentityRolesDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new IdentityRolesDbContext(options);
    }

    private static OrganizationRoleService CreateService(OrganizationDbContext context, IdentityRolesDbContext roleContext, params string[] additionalPermissions)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new OrganizationRoleOptions());
        options.Value.AssignablePermissions.AddRange(additionalPermissions);
        return new OrganizationRoleService(context, roleContext, options, NullLogger<OrganizationRoleService>.Instance);
    }
}
