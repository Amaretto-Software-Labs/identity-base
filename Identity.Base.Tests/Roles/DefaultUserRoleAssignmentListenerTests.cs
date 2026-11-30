using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Identity.Base.Identity;
using Identity.Base.Roles;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Identity.Base.Roles.Options;
using Identity.Base.Roles.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Identity.Base.Tests.Roles;

public class DefaultUserRoleAssignmentListenerTests
{
    private static IdentityRolesDbContext CreateContext(string name)
    {
        var options = new DbContextOptionsBuilder<IdentityRolesDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        return new IdentityRolesDbContext(options);
    }

    private static IOptions<RoleConfigurationOptions> CreateRoleOptions(params string[] defaultRoles)
    {
        return Microsoft.Extensions.Options.Options.Create(new RoleConfigurationOptions
        {
            DefaultUserRoles = defaultRoles.ToList(),
            Definitions = defaultRoles.Select(role => new RoleDefinition
            {
                Name = role,
                Permissions = new List<string>()
            }).ToList()
        });
    }

    [Fact]
    public async Task AssignsDefaultRoles_WhenConfigured()
    {
        using var context = CreateContext(nameof(AssignsDefaultRoles_WhenConfigured));

        // Seed role definitions
        context.Roles.Add(new Role { Name = "StandardUser" });
        await context.SaveChangesAsync();

        IRoleDbContext roleDb = context;
        var roleService = new RoleAssignmentService(roleDb, NullLogger<RoleAssignmentService>.Instance);
        var listener = new DefaultUserRoleAssignmentListener(roleService, CreateRoleOptions("StandardUser"));

        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = "test@example.com" };

        await listener.OnUserCreatedAsync(user);

        var userRoles = await context.UserRoles.Where(ur => ur.UserId == user.Id).ToListAsync();
        userRoles.Count.ShouldBe(1);
        var role = await context.Roles.FindAsync(userRoles[0].RoleId);
        role!.Name.ShouldBe("StandardUser");
    }

    [Fact]
    public async Task RegistrationPreservesAssignedRoleIds_WhenRolesChangeDuringDefaultRoleSeeding()
    {
        var database = Guid.NewGuid().ToString();
        using var context = CreateContext(database);
        var user = new ApplicationUser { Id = Guid.NewGuid() };
        var originalRole = new Role { Name = "Existing" };
        var concurrentRole = new Role { Name = "Concurrent" };
        var defaultRole = new Role { Name = "StandardUser" };
        context.Roles.AddRange(originalRole, concurrentRole);
        context.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = originalRole.Id });
        await context.SaveChangesAsync();

        var seeder = new CallbackRoleSeeder(async token =>
        {
            using var writer = CreateContext(database);
            var assignedRole = await writer.Roles.SingleAsync(role => role.Id == originalRole.Id, token);
            assignedRole.Name = "Renamed";
            writer.Roles.AddRange(new Role { Name = "Existing" }, defaultRole);
            writer.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = concurrentRole.Id });
            await writer.SaveChangesAsync(token);
        });
        var service = new RoleAssignmentService(context, NullLogger<RoleAssignmentService>.Instance, seeder);
        var listener = new DefaultUserRoleAssignmentListener(service, CreateRoleOptions(" StandardUser ", "StandardUser"));

        await listener.OnUserCreatedAsync(user);
        await listener.OnUserCreatedAsync(user);

        var finalRoleIds = await context.UserRoles.Where(grant => grant.UserId == user.Id).Select(grant => grant.RoleId).ToArrayAsync();
        finalRoleIds.ShouldBe(new[] { originalRole.Id, concurrentRole.Id, defaultRole.Id }, ignoreOrder: true);
    }

    private sealed class CallbackRoleSeeder(Func<CancellationToken, Task> seed) : IRoleSeeder
    {
        public Task SeedAsync(CancellationToken cancellationToken = default) => seed(cancellationToken);
    }

    [Fact]
    public async Task DoesNothing_WhenNoDefaultRolesConfigured()
    {
        using var context = CreateContext(nameof(DoesNothing_WhenNoDefaultRolesConfigured));

        IRoleDbContext roleDb = context;
        var roleService = new RoleAssignmentService(roleDb, NullLogger<RoleAssignmentService>.Instance);
        var listener = new DefaultUserRoleAssignmentListener(roleService, CreateRoleOptions());

        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = "test@example.com" };

        await listener.OnUserCreatedAsync(user);

        var userRoles = await context.UserRoles.Where(ur => ur.UserId == user.Id).ToListAsync();
        userRoles.ShouldBeEmpty();
    }
}
