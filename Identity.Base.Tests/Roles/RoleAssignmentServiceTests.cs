using System;
using System.Linq;
using Identity.Base.Roles;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Identity.Base.Roles.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Identity.Base.Tests.Roles;

public class RoleAssignmentServiceTests
{
    private static IdentityRolesDbContext CreateContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<IdentityRolesDbContext>()
            .UseInMemoryDatabase(databaseName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        var context = new IdentityRolesDbContext(options);
        return context;
    }

    [Fact]
    public async Task AssignRolesAsync_AddsAndRemovesRolesCorrectly()
    {
        // Arrange
        using var context = CreateContext(nameof(AssignRolesAsync_AddsAndRemovesRolesCorrectly));
        var roleA = new Role { Name = "RoleA" };
        var roleB = new Role { Name = "RoleB" };
        context.Roles.AddRange(roleA, roleB);
        context.UserRoles.Add(new UserRole { UserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), RoleId = roleA.Id });
        await context.SaveChangesAsync();

        IRoleDbContext dbContext = context;
        var service = new RoleAssignmentService(dbContext, NullLogger<RoleAssignmentService>.Instance);
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        // Act
        await service.AssignRolesAsync(userId, new[] { "RoleB" });

        // Assert
        var userRoles = await context.UserRoles.Where(ur => ur.UserId == userId).ToListAsync();
        userRoles.Count.ShouldBe(1);
        userRoles[0].RoleId.ShouldBe(roleB.Id);
    }

    [Fact]
    public async Task TryAssignRolesAsync_PreservesConcurrentGrantsOutsideTheApprovedChanges()
    {
        var database = Guid.NewGuid().ToString();
        using var context = CreateContext(database);
        var previous = new Role { Name = "Previous" };
        var requested = new Role { Name = "Requested" };
        var concurrent = new Role { Name = "Concurrent" };
        var userId = Guid.NewGuid();
        context.Roles.AddRange(previous, requested, concurrent);
        context.UserRoles.Add(new UserRole { UserId = userId, RoleId = previous.Id });
        await context.SaveChangesAsync();

        var service = new RoleAssignmentService(context, NullLogger<RoleAssignmentService>.Instance);
        var applied = await service.TryAssignRolesAsync(userId, [requested.Name], async (changed, token) =>
        {
            changed.Order().ShouldBe(new[] { previous.Name, requested.Name }.Order());
            using var otherContext = CreateContext(database);
            otherContext.UserRoles.Add(new UserRole { UserId = userId, RoleId = concurrent.Id });
            await otherContext.SaveChangesAsync(token);
            return true;
        });

        applied.ShouldBeTrue();
        (await service.GetUserRoleNamesAsync(userId)).Order().ShouldBe(new[] { concurrent.Name, requested.Name }.Order());
    }

    [Fact]
    public async Task GetEffectivePermissionsAsync_ReturnsUnionOfRolePermissions()
    {
        // Arrange
        using var context = CreateContext(nameof(GetEffectivePermissionsAsync_ReturnsUnionOfRolePermissions));
        var permissionRead = new Permission { Name = "users.read" };
        var permissionUpdate = new Permission { Name = "users.update" };
        context.Permissions.AddRange(permissionRead, permissionUpdate);

        var roleReader = new Role { Name = "Reader" };
        var roleEditor = new Role { Name = "Editor" };
        context.Roles.AddRange(roleReader, roleEditor);
        await context.SaveChangesAsync();

        context.RolePermissions.AddRange(
            new RolePermission { RoleId = roleReader.Id, PermissionId = permissionRead.Id },
            new RolePermission { RoleId = roleEditor.Id, PermissionId = permissionUpdate.Id });

        var userId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        context.UserRoles.AddRange(
            new UserRole { UserId = userId, RoleId = roleReader.Id },
            new UserRole { UserId = userId, RoleId = roleEditor.Id });

        await context.SaveChangesAsync();

        IRoleDbContext dbContext = context;
        var service = new RoleAssignmentService(dbContext, NullLogger<RoleAssignmentService>.Instance);

        // Act
        var permissions = await service.GetEffectivePermissionsAsync(userId);

        // Assert
        permissions
            .OrderBy(permission => permission)
            .ToArray()
            .ShouldBe(new[] { "users.read", "users.update" }.OrderBy(permission => permission).ToArray());
    }
}
