using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Identity.Base.Identity;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Configuration;
using Identity.Base.Roles.Entities;
using Identity.Base.Roles.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Identity.Base.Tests.Admin;

[Collection("AdminEndpoints")]
public partial class AdminRoleEndpointsTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _factory;

    public AdminRoleEndpointsTests(IdentityApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ListRoles_ReturnsSeededRoles()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-list-admin@example.com", "AdminPass!2345");

        using var client = CreateAuthorizedClient(token);
        var response = await client.GetAsync("/admin/roles");
        var responseBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, responseBody);

        var payload = JsonSerializer.Deserialize<AdminRoleListResponseDto>(responseBody, JsonOptions);
        payload.ShouldNotBeNull(responseBody);
        payload!.Items.ShouldContain(role => role.Name == "IdentityAdmin");
    }

    [Fact]
    public async Task ListRoles_CapsPageSize_AndAppliesSorting()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-paging-admin@example.com", "AdminPass!2345");

        List<string> expectedNames;
        int expectedTotal;
        using (var scope = _factory.Services.CreateScope())
        {
            var roleDb = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
            await SeedRolesAsync(roleDb, prefix: "paging-role", count: 210);

            expectedTotal = await roleDb.Roles.CountAsync();
            expectedNames = await roleDb.Roles
                .AsNoTracking()
                .OrderByDescending(role => role.Name)
                .ThenBy(role => role.Id)
                .Select(role => role.Name)
                .Skip(200)
                .Take(200)
                .ToListAsync();
        }

        using var client = CreateAuthorizedClient(token);
        var response = await client.GetAsync("/admin/roles?page=2&pageSize=500&sort=name:desc");
        var responseBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, responseBody);

        var payload = JsonSerializer.Deserialize<AdminRoleListResponseDto>(responseBody, JsonOptions);
        payload.ShouldNotBeNull();
        payload!.Page.ShouldBe(2);
        payload.PageSize.ShouldBe(200);
        payload.TotalCount.ShouldBe(expectedTotal);
        payload.Items.Count.ShouldBe(expectedNames.Count);
        payload.Items.Select(role => role.Name)
            .ToList()
            .ShouldBe(expectedNames);
    }

    [Fact]
    public async Task CreateRole_CreatesRoleWithPermissions()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-create-admin@example.com", "AdminPass!2345");
        using var client = CreateAuthorizedClient(token);

        var response = await client.PostAsJsonAsync("/admin/roles", new
        {
            Name = "SupportSupervisor",
            Description = "Supervises support agents",
            Permissions = new[] { "users.read", "users.update" }
        }, JsonOptions);

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);

        var created = await response.Content.ReadFromJsonAsync<AdminRoleDetailDto>(JsonOptions);
        created.ShouldNotBeNull();
        created!.Permissions.OrderBy(permission => permission).ToArray()
            .ShouldBe(new[] { "users.read", "users.update" }.OrderBy(permission => permission).ToArray());

        using var scope = _factory.Services.CreateScope();
        var roleDb = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var role = await roleDb.Roles.FirstOrDefaultAsync(r => r.Name == "SupportSupervisor");
        role.ShouldNotBeNull();
    }

    [Fact]
    public async Task CreateRole_AcceptsSnakeCasePermissionIds()
    {
        var (actorId, token) = await CreateAdminUserAndTokenAsync("roles-snake-case-admin@example.com", "AdminPass!2345");

        using (var scope = _factory.Services.CreateScope())
        {
            var roleDb = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
            var permission = new Permission { Name = "reports_read", Description = "View reports" };
            var reporting = new Role { Name = "ReportCatalogOperator" };
            roleDb.Permissions.Add(permission);
            roleDb.Roles.Add(reporting);
            roleDb.RolePermissions.Add(new RolePermission { RoleId = reporting.Id, PermissionId = permission.Id });
            roleDb.UserRoles.Add(new UserRole { UserId = actorId, RoleId = reporting.Id });
            await roleDb.SaveChangesAsync();
        }

        using var client = CreateAuthorizedClient(token);
        var response = await client.PostAsJsonAsync("/admin/roles", new
        {
            Name = "ReportReaders",
            Description = "Can read reports",
            Permissions = new[] { "reports_read" }
        }, JsonOptions);

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
    }

    [Fact]
    public async Task CreateRole_ReturnsValidationProblem_ForUnknownPermissionIds()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-invalid-permission-admin@example.com", "AdminPass!2345");
        using var client = CreateAuthorizedClient(token);

        var response = await client.PostAsJsonAsync("/admin/roles", new
        {
            Name = "InvalidPermissionRole",
            Permissions = new[] { "Reports Read" }
        }, JsonOptions);

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, payload);
        payload.ShouldContain("Reports Read");
        payload.ShouldContain("Unknown permissions:");
    }

    [Fact]
    public async Task UpdateRole_DetectsConcurrencyConflicts()
    {
        var (roleId, _, concurrencyStamp, token) = await CreateRoleAsync("roles-update-admin@example.com", "AdminPass!2345");
        using var client = CreateAuthorizedClient(token);

        var badRequest = new
        {
            ConcurrencyStamp = "bad-stamp",
            Permissions = new[] { "users.read" }
        };

        var response = await client.PutAsJsonAsync($"/admin/roles/{roleId:D}", badRequest, JsonOptions);
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var updateResponse = await client.PutAsJsonAsync($"/admin/roles/{roleId:D}", new
        {
            ConcurrencyStamp = concurrencyStamp,
            Description = "Updated description",
            Permissions = new[] { "users.read", "users.update" }
        }, JsonOptions);

        var payload = await updateResponse.Content.ReadAsStringAsync();
        updateResponse.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var updated = await updateResponse.Content.ReadFromJsonAsync<AdminRoleDetailDto>(JsonOptions);
        updated.ShouldNotBeNull();
        updated!.Description.ShouldBe("Updated description");
    }

    [Fact]
    public async Task UpdateRole_AcceptsLegacyCatalogPermissionIds()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-legacy-permission-admin@example.com", "AdminPass!2345");
        Guid roleId;
        string concurrencyStamp;

        using (var scope = _factory.Services.CreateScope())
        {
            var roleDb = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
            var legacyPermission = await roleDb.Permissions.FirstOrDefaultAsync(permission => permission.Name == "Reports Read");
            if (legacyPermission is null)
            {
                legacyPermission = new Permission
                {
                    Id = Guid.NewGuid(),
                    Name = "Reports Read",
                    Description = "Legacy permission"
                };
                roleDb.Permissions.Add(legacyPermission);
            }

            var role = new Role
            {
                Id = Guid.NewGuid(),
                Name = $"LegacyRole-{Guid.NewGuid():N}",
                Description = "Legacy role",
                IsSystemRole = false,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };

            role.RolePermissions.Add(new RolePermission
            {
                RoleId = role.Id,
                PermissionId = legacyPermission.Id
            });

            roleDb.Roles.Add(role);
            await roleDb.SaveChangesAsync();

            roleId = role.Id;
            concurrencyStamp = role.ConcurrencyStamp;
        }

        using var client = CreateAuthorizedClient(token);
        var response = await client.PutAsJsonAsync($"/admin/roles/{roleId:D}", new
        {
            ConcurrencyStamp = concurrencyStamp,
            Description = "Legacy description updated",
            Permissions = new[] { "Reports Read" }
        }, JsonOptions);

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
    }

    [Fact]
    public async Task DeleteRole_FailsForSystemRole()
    {
        var (_, token) = await CreateAdminUserAndTokenAsync("roles-delete-system@example.com", "AdminPass!2345");
        using var client = CreateAuthorizedClient(token);

        var listResponse = await client.GetAsync("/admin/roles");
        var listBody = await listResponse.Content.ReadAsStringAsync();
        listResponse.StatusCode.ShouldBe(HttpStatusCode.OK, listBody);
        var list = JsonSerializer.Deserialize<AdminRoleListResponseDto>(listBody, JsonOptions);
        list.ShouldNotBeNull(listBody);
        var systemRole = list!.Items.First(role => role.Name == "IdentityAdmin");

        var response = await client.DeleteAsync($"/admin/roles/{systemRole.Id:D}");
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DeleteRole_FailsWhenAssignmentsExist()
    {
        var (roleId, roleName, _, token) = await CreateRoleAsync("roles-delete-assigned@example.com", "AdminPass!2345", new[] { "users.read" });

        using (var scope = _factory.Services.CreateScope())
        {
            var assignmentService = scope.ServiceProvider.GetRequiredService<IRoleAssignmentService>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { Email = "role-assigned-user@example.com", UserName = "role-assigned-user@example.com", EmailConfirmed = true };
            await userManager.CreateAsync(user, "Str0ngP@ssword!");
            await assignmentService.AssignRolesAsync(user.Id, new[] { roleName });
        }

        using var client = CreateAuthorizedClient(token);
        var response = await client.DeleteAsync($"/admin/roles/{roleId:D}");
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DelegatedRoleEditor_CanChangeOnlyHeldPermissions_AndCannotChangeProtectedRoleIdentity()
    {
        const string email = "delegated-role-editor@example.com";
        const string password = "AdminPass!2345";
        var (actorId, _) = await CreateAdminUserAndTokenAsync(email, password);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var permissions = await db.Permissions.Where(item => item.Name == "roles.manage" || item.Name == "users.read" || item.Name == "users.lock" || item.Name == "identity.admin")
            .ToDictionaryAsync(item => item.Name);
        var editor = new Role { Name = "ScopedCatalogEditor" };
        var other = new Role { Name = "LockOperators" };
        db.Roles.AddRange(editor, other);
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = editor.Id, PermissionId = permissions["identity.admin"].Id },
            new RolePermission { RoleId = editor.Id, PermissionId = permissions["roles.manage"].Id },
            new RolePermission { RoleId = editor.Id, PermissionId = permissions["users.read"].Id },
            new RolePermission { RoleId = other.Id, PermissionId = permissions["users.lock"].Id });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IRoleAssignmentService>().AssignRolesAsync(actorId, [editor.Name]);
        var token = await _factory.CreateAccessTokenAsync(email, password, scope: "openid identity.api identity.admin");
        using var client = CreateAuthorizedClient(token);

        using var create = await client.PostAsJsonAsync("/admin/roles", new { Name = "Locks", Permissions = new[] { "users.lock" } });
        create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var selfGrant = await client.PutAsJsonAsync($"/admin/roles/{editor.Id:D}", new
        {
            editor.ConcurrencyStamp, Permissions = new[] { "roles.manage", "users.read", "users.lock" }
        });
        selfGrant.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var reservedName = await client.PostAsJsonAsync("/admin/roles", new { Name = "IdenTityADMIN", Permissions = Array.Empty<string>() });
        reservedName.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var renameToAdmin = await client.PutAsJsonAsync($"/admin/roles/{editor.Id:D}", new
        {
            editor.ConcurrencyStamp, Name = "IdenTityADMIN", Permissions = new[] { "roles.manage", "users.read" }
        });
        renameToAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var url = $"/admin/roles/{other.Id:D}";
        using var stripped = await client.PutAsJsonAsync(url, new { other.ConcurrencyStamp, Permissions = Array.Empty<string>() });
        stripped.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var renamed = await client.PutAsJsonAsync(url, new { other.ConcurrencyStamp, Name = "RenamedOperators", Permissions = new[] { "users.lock" } });
        renamed.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var deleted = await client.DeleteAsync(url);
        deleted.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var admin = await db.Roles.Include(role => role.RolePermissions).ThenInclude(grant => grant.Permission)
            .SingleAsync(role => role.Name == "IdentityAdmin");
        using var edited = await client.PutAsJsonAsync($"/admin/roles/{admin.Id:D}", new
        {
            admin.ConcurrencyStamp, Description = "Changed", Permissions = admin.RolePermissions.Select(grant => grant.Permission.Name)
        });
        edited.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await db.RolePermissions.Where(grant => grant.RoleId == editor.Id).Select(grant => grant.Permission.Name)
            .OrderBy(name => name).ToArrayAsync()).ShouldBe(["identity.admin", "roles.manage", "users.read"]);
        using var allowed = await client.PutAsJsonAsync(url, new { other.ConcurrencyStamp, Permissions = new[] { "users.read", "users.lock" } });
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RoleDefinitionWrite_RejectsConcurrentPermissionChangesUsingTheStoredStamp()
    {
        using var firstScope = _factory.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var role = new Role { Name = $"ConcurrentEditor-{Guid.NewGuid():N}" };
        first.Roles.Add(role);
        await first.SaveChangesAsync();

        using var secondScope = _factory.Services.CreateScope();
        var second = secondScope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var current = await second.Roles.SingleAsync(item => item.Id == role.Id);
        var permission = await second.Permissions.FirstAsync(item => item.Name == "users.read");
        second.RolePermissions.Add(new RolePermission { RoleId = current.Id, PermissionId = permission.Id });
        current.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await second.SaveChangesAsync();

        role.Description = "Stale edit";
        role.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
        (await second.Roles.AsNoTracking().SingleAsync(item => item.Id == role.Id)).Description.ShouldBeNull();
    }

    [Fact]
    public async Task DeleteRole_FailsWhenAssignedToAServicePrincipal()
    {
        var (id, _, _, token) = await CreateRoleAsync("roles-service-principal@example.com", "AdminPass!2345");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var assignment = new ServicePrincipalRole { RoleId = id, ServicePrincipalId = Guid.NewGuid() };
        db.ServicePrincipalRoles.Add(assignment);
        await db.SaveChangesAsync();

        using var client = CreateAuthorizedClient(token);
        using var response = await client.DeleteAsync($"/admin/roles/{id:D}");
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await db.ServicePrincipalRoles.AnyAsync(item => item.RoleId == id)).ShouldBeTrue();
    }

    [Fact]
    public async Task DeleteRole_SucceedsWhenUnused()
    {
        var (roleId, _, _, token) = await CreateRoleAsync("roles-delete-unused@example.com", "AdminPass!2345", new[] { "users.read" });
        using var client = CreateAuthorizedClient(token);

        var response = await client.DeleteAsync($"/admin/roles/{roleId:D}");
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static async Task SeedRolesAsync(IRoleDbContext context, string prefix, int count)
    {
        var existing = await context.Roles
            .Where(role => role.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToListAsync();

        if (existing.Count > 0)
        {
            var existingIds = existing.Select(role => role.Id).ToList();

            var assignments = await context.UserRoles
                .Where(userRole => existingIds.Contains(userRole.RoleId))
                .ToListAsync();
            if (assignments.Count > 0)
            {
                context.UserRoles.RemoveRange(assignments);
            }

            var rolePermissions = await context.RolePermissions
                .Where(permission => existingIds.Contains(permission.RoleId))
                .ToListAsync();
            if (rolePermissions.Count > 0)
            {
                context.RolePermissions.RemoveRange(rolePermissions);
            }

            context.Roles.RemoveRange(existing);
            await context.SaveChangesAsync();
        }

        for (var index = 0; index < count; index++)
        {
            var role = new Role
            {
                Id = Guid.NewGuid(),
                Name = $"{prefix}-{index:000}",
                Description = "Paging role sample",
                IsSystemRole = false,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };

            context.Roles.Add(role);
        }

        await context.SaveChangesAsync();
    }

    private async Task<(Guid RoleId, string RoleName, string ConcurrencyStamp, string AccessToken)> CreateRoleAsync(string adminEmail, string adminPassword, IEnumerable<string>? permissions = null)
    {
        var (adminId, token) = await CreateAdminUserAndTokenAsync(adminEmail, adminPassword);
        using var client = CreateAuthorizedClient(token);

        var roleName = $"TempRole-{Guid.NewGuid():N}";
        var response = await client.PostAsJsonAsync("/admin/roles", new
        {
            Name = roleName,
            Description = "Temporary role",
            Permissions = permissions ?? new[] { "users.read" }
        }, JsonOptions);

        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var detail = await response.Content.ReadFromJsonAsync<AdminRoleDetailDto>(JsonOptions);
        detail.ShouldNotBeNull();
        return (detail!.Id, roleName, detail.ConcurrencyStamp, token);
    }

    private async Task<(Guid UserId, string AccessToken)> CreateAdminUserAndTokenAsync(string email, string password, WebApplicationFactory<Program>? host = null)
    {
        using var scope = (host ?? _factory).Services.CreateScope();
        await scope.ServiceProvider.SeedIdentityRolesAsync();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleAssignment = scope.ServiceProvider.GetRequiredService<IRoleAssignmentService>();

        var existing = await userManager.FindByEmailAsync(email);
        if (existing is null)
        {
            var user = new ApplicationUser
            {
                Email = email,
                UserName = email,
                EmailConfirmed = true,
                DisplayName = "Admin"
            };

            var result = await userManager.CreateAsync(user, password);
            result.Succeeded.ShouldBeTrue(result.Errors.FirstOrDefault()?.Description);
            await roleAssignment.AssignRolesAsync(user.Id, new[] { "IdentityAdmin" });
            existing = user;
        }
        else
        {
            await roleAssignment.AssignRolesAsync(existing.Id, new[] { "IdentityAdmin" });
        }

        var accessToken = await _factory.CreateAccessTokenAsync(email, password, factory: host, scope: "openid profile email identity.api identity.admin");
        accessToken.ShouldNotBeNullOrWhiteSpace();

        return (existing!.Id, accessToken);
    }

    private HttpClient CreateAuthorizedClient(string token, WebApplicationFactory<Program>? host = null)
    {
        var client = (host ?? _factory).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record AdminRoleSummaryDto(Guid Id, string Name, string? Description, bool IsSystemRole, string ConcurrencyStamp, List<string> Permissions, int UserCount);

    private sealed record AdminRoleDetailDto(Guid Id, string Name, string? Description, bool IsSystemRole, string ConcurrencyStamp, List<string> Permissions);

    private sealed record AdminRoleListResponseDto(int Page, int PageSize, int TotalCount, List<AdminRoleSummaryDto> Items);
}
