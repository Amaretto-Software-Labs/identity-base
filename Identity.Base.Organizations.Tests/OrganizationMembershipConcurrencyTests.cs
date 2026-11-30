using System.Data;
using System.Data.Common;
using Identity.Base.Data;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Domain;
using Identity.Base.Organizations.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Shouldly;

namespace Identity.Base.Organizations.Tests;

public sealed class OrganizationMembershipConcurrencyTests : IAsyncLifetime
{
    private readonly string _connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=True";
    private readonly Guid _organizationId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _memberRole = Guid.NewGuid();
    private readonly Guid _ownerRole = Guid.NewGuid();
    private SqliteConnection _keepAlive = null!;

    public async Task InitializeAsync()
    {
        _keepAlive = new SqliteConnection(_connectionString);
        await _keepAlive.OpenAsync();
        await using var db = CreateContext();
        await db.Database.EnsureCreatedAsync();
        db.Organizations.Add(new Organization { Id = _organizationId, DisplayName = "Test organization", Slug = "test" });
        db.OrganizationRoles.AddRange(
            new OrganizationRole { Id = _memberRole, OrganizationId = _organizationId, Name = "Member" },
            new OrganizationRole { Id = _ownerRole, OrganizationId = _organizationId, Name = "Owner" });
        db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = _organizationId, UserId = _userId });
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => _keepAlive.DisposeAsync().AsTask();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAppliesOnlyApprovedChanges_WhenOwnerRoleIsConcurrentlyRevokedOrGranted(bool initiallyOwner)
    {
        await using var db = CreateContext();
        await using var app = CreateAppContext();
        var service = new OrganizationMembershipService(db, app);
        if (initiallyOwner) await service.AddRolesAsync(_organizationId, _userId, [_ownerRole]);

        var request = new OrganizationMembershipUpdateRequest
        {
            OrganizationId = _organizationId, UserId = _userId,
            RoleIds = initiallyOwner ? [_ownerRole, _memberRole] : [_memberRole]
        };
        var updated = await service.TryUpdateMembershipAsync(request, async (changedIds, token) =>
        {
            changedIds.ShouldBe([_memberRole]);
            await using var otherDb = CreateContext();
            var other = new OrganizationMembershipService(otherDb, app);
            await other.UpdateMembershipAsync(new OrganizationMembershipUpdateRequest
            {
                OrganizationId = _organizationId, UserId = _userId, RoleIds = initiallyOwner ? [] : [_ownerRole]
            }, token);
            return true;
        });

        Guid[] expected = initiallyOwner ? [_memberRole] : [_ownerRole, _memberRole];
        updated.ShouldNotBeNull().RoleAssignments.Select(item => item.RoleId).Order().ShouldBe(expected.Order());
        (await ReadRoleIdsAsync()).Order().ShouldBe(expected.Order());
    }

    [Fact]
    public async Task DeletePreservesMembership_WhenAnotherConnectionAddsAnUnapprovedRole()
    {
        await using var db = CreateContext();
        await using var app = CreateAppContext();
        var service = new OrganizationMembershipService(db, app);
        await service.AddRolesAsync(_organizationId, _userId, [_memberRole]);

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() =>
            service.TryRemoveMemberAsync(_organizationId, _userId, async (ids, token) =>
            {
                ids.ShouldBe([_memberRole]);
                await using var otherDb = CreateContext();
                await new OrganizationMembershipService(otherDb, app).AddRolesAsync(_organizationId, _userId, [_ownerRole], token);
                return true;
            }));
        (await ReadRoleIdsAsync()).Order().ShouldBe(new[] { _memberRole, _ownerRole }.Order());
        (await db.OrganizationMemberships.AsNoTracking().CountAsync()).ShouldBe(1);

        var removed = await service.TryRemoveMemberAsync(_organizationId, _userId,
            (ids, _) => Task.FromResult(ids.ToHashSet().SetEquals([_memberRole, _ownerRole])));
        removed.ShouldBeTrue();
        (await ReadRoleIdsAsync()).ShouldBeEmpty();
        (await db.OrganizationMemberships.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteSerializesACompetingGrantBetweenComparisonAndCascade()
    {
        await using var app = CreateAppContext();
        var competingGrantAttempted = false;
        var beforeDelete = new BeforeDelete(async () =>
        {
            await using var competingDb = CreateContext();
            competingDb.Database.SetCommandTimeout(1);
            competingDb.OrganizationRoleAssignments.Add(new OrganizationRoleAssignment
            {
                OrganizationId = _organizationId, UserId = _userId, RoleId = _ownerRole
            });
            var error = await Should.ThrowAsync<DbUpdateException>(() => competingDb.SaveChangesAsync());
            var sqlite = error.InnerException.ShouldBeOfType<SqliteException>();
            new[] { 5, 6 }.ShouldContain(sqlite.SqliteErrorCode); // SQLITE_BUSY / SQLITE_LOCKED
            competingGrantAttempted = true;
        });
        await using var db = CreateContext(beforeDelete);
        var service = new OrganizationMembershipService(db, app);

        var removed = await service.TryRemoveMemberAsync(_organizationId, _userId,
            (ids, _) => Task.FromResult(ids.Count == 0));
        removed.ShouldBeTrue();
        competingGrantAttempted.ShouldBeTrue();
        (await ReadRoleIdsAsync()).ShouldBeEmpty();
    }

    private sealed class BeforeDelete(Func<Task> action) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
            {
                command.Transaction.ShouldNotBeNull().IsolationLevel.ShouldBe(IsolationLevel.Serializable);
                await action();
            }
            return result;
        }
    }

    private OrganizationDbContext CreateContext(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<OrganizationDbContext>()
        .UseSqlite(_connectionString).AddInterceptors(interceptors).Options);

    private static AppDbContext CreateAppContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private async Task<Guid[]> ReadRoleIdsAsync()
    {
        await using var db = CreateContext();
        return await db.OrganizationRoleAssignments.Select(item => item.RoleId).ToArrayAsync();
    }
}
