using Identity.Base.Roles;
using Identity.Base.Roles.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Roles;

public sealed class InMemoryRoleDeletionConcurrencyTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RoleDeletionAndGrantCannotBothCommit(bool deleteFirst, bool servicePrincipal)
    {
        // A shared EF 10 InMemory store must also share the model used for composite keys.
        await using var provider = new ServiceCollection().AddEntityFrameworkInMemoryDatabase().BuildServiceProvider();
        var name = Guid.NewGuid().ToString();
        IdentityRolesDbContext Open(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<IdentityRolesDbContext>()
                .UseInternalServiceProvider(provider)
                .UseInMemoryDatabase(name)
                .AddInterceptors(interceptors).Options);

        await using var verify = Open();
        var role = new Role { Name = "Deployer" };
        verify.Roles.Add(role);
        var permission = new Permission { Name = "deployments.read" };
        verify.Permissions.Add(permission);
        verify.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = permission.Id });
        verify.SaveChanges();

        var pause = new PauseCommit();
        await using var first = Open(pause);
        await using var second = Open();
        var deleteDb = deleteFirst ? first : second;
        var grantDb = deleteFirst ? second : first;
        deleteDb.Roles.Remove(await deleteDb.Roles.SingleAsync());
        var subject = Guid.NewGuid();
        if (servicePrincipal)
        {
            grantDb.ServicePrincipalRoles.Add(new ServicePrincipalRole { ServicePrincipalId = subject, RoleId = role.Id });
        }
        else
        {
            grantDb.UserRoles.Add(new UserRole { UserId = subject, RoleId = role.Id });
        }

        var firstWrite = first.SaveChangesAsync();
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondWrite = second.SaveChangesAsync();
        try
        {
            secondWrite.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        await firstWrite;
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => secondWrite);

        (await verify.Roles.AnyAsync(item => item.Id == role.Id)).ShouldBe(!deleteFirst);
        (await verify.RolePermissions.AnyAsync(item => item.RoleId == role.Id)).ShouldBe(!deleteFirst);
        (await verify.UserRoles.AnyAsync(item => item.RoleId == role.Id)).ShouldBe(!deleteFirst && !servicePrincipal);
        (await verify.ServicePrincipalRoles.AnyAsync(item => item.RoleId == role.Id)).ShouldBe(!deleteFirst && servicePrincipal);
        Should.Throw<DbUpdateConcurrencyException>(() => second.SaveChanges());
    }

    private sealed class PauseCommit : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
