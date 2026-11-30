using System.Data;
using System.Data.Common;
using System.Net;
using Identity.Base.Roles;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Admin;

public partial class AdminRoleEndpointsTests
{
    [Theory]
    [InlineData("user", false)]
    [InlineData("service principal", false)]
    [InlineData("role edit", false)]
    [InlineData("user", true)]
    [InlineData("service principal", true)]
    public async Task DeleteRole_SerializesChangesAfterAuthorization(string change, bool writeDuringDelete)
    {
        var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=True;Default Timeout=1";
        await using var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync();
        var competingOptions = new DbContextOptionsBuilder<IdentityRolesDbContext>().EnableServiceProviderCaching(false)
            .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .UseSqlite(connectionString).Options;
        await using var competingDb = new IdentityRolesDbContext(competingOptions);
        await competingDb.Database.EnsureCreatedAsync();
        var role = new Role { Name = "ConcurrentRole" };
        competingDb.Roles.Add(role);
        await competingDb.SaveChangesAsync();

        competingDb.Database.SetCommandTimeout(1);
        var beforeDelete = new BeforeSerializableRoleDelete();
        var deleteCommand = new DuringRoleDelete();
        var requestOptions = new DbContextOptionsBuilder<IdentityRolesDbContext>().EnableServiceProviderCaching(false)
            .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .UseSqlite(connectionString).AddInterceptors(beforeDelete, deleteCommand).Options;
        using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<IRoleDbContext>(_ => new IdentityRolesDbContext(requestOptions))));
        var (_, token) = await CreateAdminUserAndTokenAsync($"roles-race-{Guid.NewGuid():N}@example.com", "AdminPass!2345", host);
        using var client = CreateAuthorizedClient(token, host);
        var assignee = Guid.NewGuid();
        async Task CompetingWriteAsync()
        {
            switch (change)
            {
                case "user":
                    competingDb.UserRoles.Add(new UserRole { UserId = assignee, RoleId = role.Id });
                    break;
                case "service principal":
                    competingDb.ServicePrincipalRoles.Add(new ServicePrincipalRole { ServicePrincipalId = assignee, RoleId = role.Id });
                    break;
                case "role edit":
                    role.ConcurrencyStamp = Guid.NewGuid().ToString("N");
                    role.Description = "Updated during deletion";
                    break;
            }
            await competingDb.SaveChangesAsync();
        }

        if (writeDuringDelete)
        {
            deleteCommand.OnDelete = async () =>
            {
                var error = await Should.ThrowAsync<DbUpdateException>(CompetingWriteAsync);
                var sqliteError = error.InnerException.ShouldBeOfType<SqliteException>();
                new[] { 5, 6 }.ShouldContain(sqliteError.SqliteErrorCode); // SQLITE_BUSY / SQLITE_LOCKED
            };
        }
        else
        {
            beforeDelete.WriteOnOtherConnection = CompetingWriteAsync;
        }

        using var response = await client.DeleteAsync($"/admin/roles/{role.Id:D}");
        if (writeDuringDelete)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
            deleteCommand.Ran.ShouldBeTrue();
            (await competingDb.Roles.AnyAsync(item => item.Id == role.Id)).ShouldBeFalse();
            return;
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        beforeDelete.Ran.ShouldBeTrue();
        (await competingDb.Roles.AsNoTracking().SingleAsync(item => item.Id == role.Id)).ConcurrencyStamp.ShouldBe(role.ConcurrencyStamp);
        (await competingDb.UserRoles.AnyAsync(item => item.RoleId == role.Id && item.UserId == assignee)).ShouldBe(change == "user");
        (await competingDb.ServicePrincipalRoles.AnyAsync(item => item.RoleId == role.Id && item.ServicePrincipalId == assignee))
            .ShouldBe(change == "service principal");
    }

    private sealed class DuringRoleDelete : DbCommandInterceptor
    {
        public Func<Task>? OnDelete { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) && OnDelete is { } write)
            {
                command.Transaction.ShouldNotBeNull().IsolationLevel.ShouldBe(IsolationLevel.Serializable);
                OnDelete = null;
                await write();
                Ran = true;
            }
            return result;
        }
    }

    private sealed class BeforeSerializableRoleDelete : DbTransactionInterceptor
    {
        public Func<Task>? WriteOnOtherConnection { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (eventData.IsolationLevel == IsolationLevel.Serializable && WriteOnOtherConnection is { } write)
            {
                WriteOnOtherConnection = null;
                await write();
                Ran = true;
            }
            return result;
        }
    }
}
