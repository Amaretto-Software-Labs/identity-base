using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Identity.Base.Data;
using Identity.Base.Identity;
using Identity.Base.Logging;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Passkeys;

[Collection("AdminEndpoints")]
public sealed class PasskeyAdminTests(IdentityApiFactory factory) : IClassFixture<IdentityApiFactory>
{
    [DatabaseFact("PostgreSql")]
    public Task RevokeWithPostgresRetries() => RevokeAsync("PostgreSql");

    [DatabaseFact("SqlServer")]
    public Task RevokeWithSqlServerRetries() => RevokeAsync("SqlServer");

    [Fact]
    public Task RevokeInMemory() => RevokeAsync(null);

    private async Task RevokeAsync(string? provider)
    {
        var retry = provider is null ? null : new LostCommit();
        using var host = factory.Enable(provider: provider, transaction: retry);
        using var client = host.Browser();
        var admin = await host.CreateUserAsync();
        var target = await host.CreateUserAsync();
        var path = $"/admin/users/{target.Id}/passkeys/revoke";
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        if (provider is not null)
        {
            db.Database.IsRelational().ShouldBeTrue();
            db.Database.CreateExecutionStrategy().RetriesOnFailure.ShouldBeTrue();
        }

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(target.Id.ToString()))!;
        var originalStamp = account.SecurityStamp;
        (await users.AddOrUpdatePasskeyAsync(account, PasskeyDatabase.TestCredential())).Succeeded.ShouldBeTrue();
        (await users.AddOrUpdatePasskeyAsync(account, PasskeyDatabase.TestCredential())).Succeeded.ShouldBeTrue();

        var token = await factory.CreateAccessTokenAsync(target.Email!, PasskeyHost.Password, host, "openid profile email identity.api");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.PostAsync(path, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.GetAsync("/users/me/passkeys")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await db.UserPasskeys.CountAsync(key => key.UserId == target.Id)).ShouldBe(2);

        var roles = services.GetRequiredService<IRoleAssignmentService>();
        await roles.AssignRolesAsync(admin.Id, ["IdentityAdmin"]);
        token = await factory.CreateAccessTokenAsync(admin.Email!, PasskeyHost.Password, host);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        retry?.Arm();
        using var response = await client.PostAsync(path, null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revoked").GetInt32().ShouldBe(2);
        if (retry is not null) retry.Attempts.ShouldBe(2);
        db.ChangeTracker.Clear();
        (await db.UserPasskeys.AnyAsync(key => key.UserId == target.Id)).ShouldBeFalse();
        var restored = (await users.FindByIdAsync(target.Id.ToString()))!;
        restored.SecurityStamp.ShouldNotBe(originalStamp);
        (await users.CheckPasswordAsync(restored, PasskeyHost.Password)).ShouldBeTrue();

        var audit = services.GetRequiredService<IRoleDbContext>();
        var entry = await audit.AuditEntries.SingleAsync(row =>
            row.Action == AuditEventTypes.AdminPasskeysRevoked && row.TargetUserId == target.Id);
        entry.ActorUserId.ShouldBe(admin.Id);
    }

    private sealed class LostCommit : DbTransactionInterceptor
    {
        private bool _armed;
        public int Attempts { get; private set; }

        public void Arm() => _armed = true;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (_armed && ++Attempts == 1) throw new TimeoutException("Lost commit acknowledgement");
            return Task.CompletedTask;
        }
    }
}
