using Identity.Base.Roles;
using Identity.Base.ServicePrincipals.Data;
using Identity.Base.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Identity.Base.Identity;
using Identity.Base.Options;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using System.Net.Http.Json;

namespace Identity.Base.Tests.Passkeys;

internal static class PasskeyHost
{
    internal const string Origin = "https://localhost:5174";
    internal const string Password = "OnlyForTests123!";

    internal static WebApplicationFactory<Program> Enable(this IdentityApiFactory factory,
        TestAuthenticator? authenticator = null, string? provider = null,
        DbTransactionInterceptor? transaction = null, TimeProvider? clock = null)
    {
        return factory.WithWebHostBuilder(builder =>
        {
            if (provider is not null)
            {
                var connection = PasskeyDatabase.Connection(provider);
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    var values = new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Primary"] = connection,
                        ["Database:Provider"] = provider
                    };
                    foreach (var model in new[] { "AppDbContext", "IdentityRolesDbContext", "ServicePrincipalDbContext", "OrganizationDbContext" })
                        values[$"Database:Migrations:{model}"] = $"Identity.Base.Host.{provider}Migrations";
                    config.AddInMemoryCollection(values);
                });
            }

            builder.ConfigureServices(services =>
            {
                services.PostConfigure<CorsSettings>(options => options.AllowedOrigins = [Origin]);
                services.PostConfigure<PasskeyOptions>(options =>
                {
                    options.Enabled = true;
                    options.ServerDomain = "localhost";
                    options.AllowedOrigins = [Origin];
                    options.MaxPasskeysPerUser = 1;
                });
                if (provider is not null)
                {
                    services.ConfigureDbContext<AppDbContext>(PasskeyDatabase.ConfigureIsolatedHost);
                    services.ConfigureDbContext<IdentityRolesDbContext>(PasskeyDatabase.ConfigureIsolatedHost);
                    services.ConfigureDbContext<ServicePrincipalDbContext>(PasskeyDatabase.ConfigureIsolatedHost);
                }
                if (transaction is not null)
                    services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(transaction));
                if (clock is not null) services.AddSingleton(clock);
                if (authenticator is not null)
                    services.AddSingleton<IPasskeyHandler<ApplicationUser>>(authenticator);
            });
        });
    }

    internal static HttpClient Browser(this WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Add("Origin", Origin);
        client.DefaultRequestHeaders.Add("X-Identity-Passkey", "1");
        return client;
    }

    internal static async Task<ApplicationUser> CreateUserAsync(this WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email, EmailConfirmed = true };
        (await users.CreateAsync(user, Password)).Succeeded.ShouldBeTrue();
        return user;
    }

    internal static async Task LoginAsync(this HttpClient client, ApplicationUser user)
    {
        using var response = await client.PostAsJsonAsync("/auth/login",
            new { user.Email, password = Password, clientId = "spa-client" });
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
    }
}

// Simulate only the browser authenticator boundary. Identity, cookies, database and MFA use real services.
internal sealed class TestAuthenticator : IPasskeyHandler<ApplicationUser>
{
    public ApplicationUser Account { get; set; } = null!;
    private readonly UserPasskeyInfo _credential = PasskeyDatabase.TestCredential();

    public Task<PasskeyCreationOptionsResult> MakeCreationOptionsAsync(PasskeyUserEntity user, HttpContext context) =>
        Task.FromResult(new PasskeyCreationOptionsResult { CreationOptionsJson = "{}", AttestationState = user.Id });

    public Task<PasskeyAttestationResult> PerformAttestationAsync(PasskeyAttestationContext context) =>
        Task.FromResult(PasskeyAttestationResult.Success(_credential, new PasskeyUserEntity
            { Id = context.AttestationState!, Name = "pilot", DisplayName = "pilot" }));

    public Task<PasskeyRequestOptionsResult> MakeRequestOptionsAsync(ApplicationUser? user, HttpContext context) =>
        Task.FromResult(new PasskeyRequestOptionsResult { RequestOptionsJson = "{}", AssertionState = "test" });

    public Task<PasskeyAssertionResult<ApplicationUser>> PerformAssertionAsync(PasskeyAssertionContext context)
    {
        context.AssertionState.ShouldBe("test");
        return Task.FromResult(PasskeyAssertionResult.Success(_credential, Account));
    }
}

internal sealed class SessionClock : TimeProvider
{
    public TimeSpan Offset { get; set; }
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.Add(Offset);
}
