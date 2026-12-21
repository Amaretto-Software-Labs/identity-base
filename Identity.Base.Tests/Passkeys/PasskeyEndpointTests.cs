using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Identity.Base.Features.Authentication.Passkeys;
using Identity.Base.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Passkeys;

public class PasskeyEndpointTests(IdentityApiFactory factory) : IClassFixture<IdentityApiFactory>
{
    private const string Keys = "/users/me/passkeys";
    private const string Login = "/auth/passkeys/authentication";
    private const string Config = "/auth/passkeys/configuration";
    private static readonly object Client = new { clientId = "spa-client" };
    private static readonly object Assertion = new { clientId = "spa-client", credential = new { } };

    [Fact]
    public async Task DisabledHostsExposeOnlyConfiguration()
    {
        using var client = factory.Browser();
        (await client.GetFromJsonAsync<JsonElement>(Config)).GetProperty("enabled").GetBoolean().ShouldBeFalse();
        (await client.PostAsJsonAsync(Login + "/options", Client)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task NativeOptionsRequireTrustedBrowserAndPublicClient()
    {
        using var host = factory.Enable();
        using var client = host.Browser();
        (await client.GetFromJsonAsync<JsonElement>(Config)).GetProperty("enabled").GetBoolean().ShouldBeTrue();
        (await client.PostAsJsonAsync(Login + "/options", new { clientId = "unknown" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var response = await client.PostAsJsonAsync(Login + "/options", Client);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var options = await response.Content.ReadFromJsonAsync<JsonElement>();
        options.GetProperty("rpId").GetString().ShouldBe("localhost");
        options.GetProperty("userVerification").GetString().ShouldBe("required");
        (await client.PostAsJsonAsync(Login, Assertion)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("X-Identity-Passkey");
        (await client.PostAsJsonAsync(Login + "/options", Client)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AccountCanEnrollSignInRenameAndRemove()
    {
        var authenticator = new TestAuthenticator();
        using var host = factory.Enable(authenticator);
        using var client = host.Browser();
        authenticator.Account = await host.CreateUserAsync();
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await client.LoginAsync(authenticator.Account);
        var key = await EnrollAsync(client);
        (await client.PostAsync(Keys + "/creation/options", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await client.PostAsync("/auth/logout", null);
        (await client.PostAsJsonAsync(Login + "/options", Client)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Login, Assertion)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Login, Assertion)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var saved = (await client.GetFromJsonAsync<PasskeySummary[]>(Keys))!.Single();
        saved.Id.ShouldBe(key.Id);
        (await client.PostAsync(Keys + "/creation/options", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var path = $"{Keys}/{key.Id}";
        (await client.PutAsJsonAsync(path, new { name = "Office", saved.ConcurrencyStamp })).EnsureSuccessStatusCode();
        var renamed = (await client.GetFromJsonAsync<PasskeySummary[]>(Keys))!.Single();
        renamed.Name.ShouldBe("Office");
        renamed.ConcurrencyStamp.ShouldNotBe(saved.ConcurrencyStamp);
        (await client.PutAsJsonAsync(path, new { name = "Old name", saved.ConcurrencyStamp })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var remove = new HttpRequestMessage(HttpMethod.Delete, path);
        remove.Headers.IfMatch.ParseAdd($"\"{renamed.ConcurrencyStamp}\"");
        (await client.SendAsync(remove)).EnsureSuccessStatusCode();
        (await client.GetFromJsonAsync<PasskeySummary[]>(Keys))!.ShouldBeEmpty();
        await client.PostAsync("/auth/logout", null);
        (await client.PostAsJsonAsync(Login + "/options", Client)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Login, Assertion)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await client.LoginAsync(authenticator.Account);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MfaRequiresCompletionAndAnUnchangedSecurityStamp(bool revoked)
    {
        var authenticator = new TestAuthenticator();
        using var host = factory.Enable(authenticator);
        using var client = host.Browser();
        var account = await host.CreateUserAsync();
        await client.LoginAsync(account);
        await EnrollAsync(client);
        await client.PostAsync("/auth/logout", null);
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.Id.ToString()))!;
        (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1);
        authenticator.Account = user;
        (await client.PostAsJsonAsync(Login + "/options", Client)).EnsureSuccessStatusCode();
        using var response = await client.PostAsJsonAsync(Login, Assertion);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        payload.GetProperty("requiresTwoFactor").GetBoolean().ShouldBeTrue();
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        if (revoked)
        {
            var management = scope.ServiceProvider.GetRequiredService<PasskeyManagement>();
            (await management.RevokeAllAsync(account.Id, default)).Count.ShouldBe(1);
        }

        using var verified = await client.PostAsJsonAsync("/auth/mfa/verify", new { method = "recovery", code = codes!.Single() });
        var expected = revoked ? HttpStatusCode.Unauthorized : HttpStatusCode.OK;
        verified.StatusCode.ShouldBe(expected, await verified.Content.ReadAsStringAsync());
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(expected);
        if (revoked) return;

        (await client.PostAsync(Keys + "/creation/options", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var key = (await client.GetFromJsonAsync<PasskeySummary[]>(Keys))!.Single();
        using var rename = await client.PutAsJsonAsync($"{Keys}/{key.Id}", new { name = "Office", key.ConcurrencyStamp });
        rename.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsLockedOrUnconfirmedAccounts(bool locked)
    {
        var authenticator = new TestAuthenticator();
        using var host = factory.Enable(authenticator);
        using var client = host.Browser();
        var account = await host.CreateUserAsync();
        await client.LoginAsync(account);
        await EnrollAsync(client);
        await client.PostAsync("/auth/logout", null);
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.Id.ToString()))!;
        if (locked) user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10);
        else user.EmailConfirmed = false;
        (await users.UpdateAsync(user)).Succeeded.ShouldBeTrue();
        authenticator.Account = user;

        (await client.PostAsJsonAsync(Login + "/options", Client)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Login, Assertion)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ManagementRequiresRecentVerificationAndTheSameAccount()
    {
        var clock = new SessionClock();
        using var host = factory.Enable(new TestAuthenticator(), clock: clock);
        using var client = host.Browser();
        await client.LoginAsync(await host.CreateUserAsync());
        var key = await EnrollAsync(client);
        var path = $"{Keys}/{key.Id}";
        var edit = new { name = "Office", key.ConcurrencyStamp };

        using var other = host.Browser();
        await other.LoginAsync(await host.CreateUserAsync());
        (await other.PutAsJsonAsync(path, edit)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        clock.Offset = TimeSpan.FromMinutes(11);
        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync(path, edit)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [DatabaseFact("PostgreSql")]
    public Task ConcurrentRenamePostgres() => RenameOnceAsync("PostgreSql");

    [DatabaseFact("SqlServer")]
    public Task ConcurrentRenameSqlServer() => RenameOnceAsync("SqlServer");

    private async Task RenameOnceAsync(string provider)
    {
        using var host = factory.Enable(new TestAuthenticator(), provider: provider);
        using var client = host.Browser();
        await client.LoginAsync(await host.CreateUserAsync());
        var key = await EnrollAsync(client);
        var path = $"{Keys}/{key.Id}";
        var results = await Task.WhenAll(new[] { "Office", "Home" }.Select(name =>
            client.PutAsJsonAsync(path, new { name, key.ConcurrencyStamp })));

        results.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        var stored = (await client.GetFromJsonAsync<PasskeySummary[]>(Keys))!.Single();
        stored.Name.ShouldBe(results[0].IsSuccessStatusCode ? "Office" : "Home");
    }

    [Fact]
    public async Task ChallengesExpireAndAreConsumedOnce()
    {
        using var store = new LocalPasskeyChallengeStore();
        await store.StoreAsync("expired", "test", TimeSpan.FromTicks(1), default);
        await Task.Delay(TimeSpan.FromMilliseconds(10));
        (await store.TakeAsync("expired", default)).ShouldBeNull();

        await store.StoreAsync("current", "test", TimeSpan.FromMinutes(1), default);
        var reads = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => store.TakeAsync("current", default))));
        reads.Count(state => state == "test").ShouldBe(1);
    }

    private static async Task<PasskeySummary> EnrollAsync(HttpClient client)
    {
        using var options = await client.PostAsync(Keys + "/creation/options", null);
        options.StatusCode.ShouldBe(HttpStatusCode.OK, await options.Content.ReadAsStringAsync());
        using var created = await client.PostAsJsonAsync(Keys, new { name = "Laptop", credential = new { } });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<PasskeySummary>())!;
    }
}
