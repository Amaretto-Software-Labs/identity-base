using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Identity.Base.Features.Authentication.Passkeys;
using Identity.Base.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Passkeys;

public class PasskeyVerificationTests(IdentityApiFactory factory) : IClassFixture<IdentityApiFactory>
{
    private const string Keys = "/users/me/passkeys";
    private const string Options = Keys + "/creation/options";

    [Fact]
    public void PreviousReleaseTimestampRequiresFreshSignIn()
    {
        var now = DateTimeOffset.UtcNow;
        var properties = new AuthenticationProperties();
        properties.SetString(".identity.verified", now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));

        PasskeyVerification.AllowsWrite(properties, "POST", now).ShouldBeFalse();
        PasskeyVerification.AllowsWrite(properties, "PUT", now).ShouldBeFalse();
        PasskeyVerification.AllowsWrite(properties, "DELETE", now).ShouldBeFalse();
    }

    [Fact]
    public async Task LinkingSessionRequiresReauthenticationForEveryWrite()
    {
        using var host = factory.Enable(new TestAuthenticator());
        var user = await host.CreateUserAsync();
        using var client = host.Browser();
        var token = await factory.CreateAccessTokenAsync(user.Email!, PasskeyHost.Password, host, "openid identity.api");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/external/link-session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var link = await client.SendAsync(request);
        link.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await client.GetAsync(Keys)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await RequireSignInAsync(await client.PostAsync(Options, null));
        await RequireSignInAsync(await client.PostAsJsonAsync(Keys, new { name = "Test", credential = new { } }));
        var path = $"{Keys}/{Guid.NewGuid()}";
        await RequireSignInAsync(await client.PutAsJsonAsync(path, new { name = "Test", concurrencyStamp = "test" }));
        using var remove = new HttpRequestMessage(HttpMethod.Delete, path);
        remove.Headers.IfMatch.ParseAdd("\"test\"");
        await RequireSignInAsync(await client.SendAsync(remove));

        await RefreshProfileAsync(client);
        await RequireSignInAsync(await client.PostAsync(Options, null));
        await client.LoginAsync(user);
        (await client.PostAsync(Options, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ProfileRefreshPreservesOriginalVerificationTime()
    {
        var clock = new SessionClock();
        using var host = factory.Enable(new TestAuthenticator(), clock: clock);
        using var client = host.Browser();
        await client.LoginAsync(await host.CreateUserAsync());

        clock.Offset = TimeSpan.FromMinutes(8);
        await RefreshProfileAsync(client);
        (await client.PostAsync(Options, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        clock.Offset = TimeSpan.FromMinutes(11);
        await RequireSignInAsync(await client.PostAsJsonAsync(Keys, new { name = "Test", credential = new { } }));
        await RequireSignInAsync(await client.PostAsync(Options, null));
    }

    [Fact]
    public async Task LinkedProviderSignInAllowsEnrollment()
    {
        using var host = factory.Enable(new TestAuthenticator());
        using var client = host.Browser();
        var account = await host.CreateUserAsync();
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.Id.ToString()))!;
        await SignInWithLinkedProviderAsync(client, users, user);
        (await client.PostAsync(Options, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrollmentWindowStartsAtMfaCompletion(bool linkedProvider)
    {
        var clock = new SessionClock();
        using var host = factory.Enable(new TestAuthenticator(), clock: clock);
        using var client = host.Browser();
        var account = await host.CreateUserAsync();
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.Id.ToString()))!;
        (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1);

        if (linkedProvider)
            await SignInWithLinkedProviderAsync(client, users, user);
        else
            await client.LoginAsync(user);
        (await client.PostAsync(Options, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        clock.Offset = TimeSpan.FromMinutes(2);
        using var verified = await client.PostAsJsonAsync("/auth/mfa/verify", new { method = "recovery", code = codes!.Single() });
        verified.StatusCode.ShouldBe(HttpStatusCode.OK);
        clock.Offset = TimeSpan.FromMinutes(11);
        (await client.PostAsync(Options, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        clock.Offset = TimeSpan.FromMinutes(13);
        await RequireSignInAsync(await client.PostAsync(Options, null));
    }

    private static async Task SignInWithLinkedProviderAsync(
        HttpClient client, UserManager<ApplicationUser> users, ApplicationUser user)
    {
        var key = Guid.NewGuid().ToString("N");
        (await users.AddLoginAsync(user, new(IdentityApiFactory.FakeGoogleScheme, key, "Google"))).Succeeded.ShouldBeTrue();

        using var start = await client.GetAsync($"/auth/external/google/start?email={Uri.EscapeDataString(user.Email!)}&key={key}&returnUrl=/");
        start.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using var signedIn = await client.GetAsync(start.Headers.Location);
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task RefreshProfileAsync(HttpClient client)
    {
        var profile = await client.GetFromJsonAsync<JsonElement>("/users/me");
        using var refreshed = await client.PutAsJsonAsync("/users/me/profile", new
        {
            concurrencyStamp = profile.GetProperty("concurrencyStamp").GetString(),
            metadata = new { displayName = "Test User", company = "Example" }
        });
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task RequireSignInAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            problem.GetProperty("code").GetString().ShouldBe("reauthenticate");
        }
    }
}
