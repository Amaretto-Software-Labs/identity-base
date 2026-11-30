using System.Security.Claims;
using Identity.Base.OpenIddict;
using Identity.Base.OpenIddict.Handlers;
using Identity.Base.Roles.Configuration;
using Identity.Base.Roles.Options;
using Identity.Base.Roles.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Shouldly;

namespace Identity.Base.Tests.Roles;

public class GlobalPermissionScopeTests(IdentityApiFactory factory) : IClassFixture<IdentityApiFactory>
{
    [Theory]
    [InlineData("authorize", false)]
    [InlineData("authorization_code", false)]
    [InlineData("refresh_token", false)]
    [InlineData("password", false)]
    [InlineData("urn:ietf:params:oauth:grant-type:device_code", false)]
    [InlineData("authorize", true)]
    [InlineData("authorization_code", true)]
    [InlineData("refresh_token", true)]
    [InlineData("client_credentials", true)]
    [InlineData("custom_grant", true)]
    [InlineData("refresh_token", false, true)]
    [InlineData("authorization_code", false, false, true)]
    public async Task ReservedScopeRequiresCurrentGlobalGrant(string stage, bool globalAdmin,
        bool boundToAdminOnly = false, bool requestsAdminOnly = false)
    {
        using var store = factory.Services.CreateScope();
        using var provider = CreateProvider(store, new GlobalRoles(globalAdmin));
        var request = stage == "authorize" ? new OpenIddictRequest { ResponseType = "code" } : new OpenIddictRequest { GrantType = stage };
        if (requestsAdminOnly) request.Resources = ["identity.admin"];
        var principal = Principal(["openid", "identity.api", "identity.admin"],
            boundToAdminOnly ? ["identity.admin"] : ["identity.api", "identity.admin"]);

        await ApplyFilterAsync(provider, request, principal);

        var keepsAdmin = globalAdmin && stage != "client_credentials" && stage != "custom_grant";
        principal.HasScope("openid").ShouldBeTrue();
        principal.HasScope("identity.admin").ShouldBe(keepsAdmin);
        principal.HasResource("identity.admin").ShouldBe(keepsAdmin);
        principal.HasResource("identity.api").ShouldBe(!boundToAdminOnly && !requestsAdminOnly);
        principal.FindFirstValue("identity.permissions").ShouldBe(keepsAdmin ? "projects.read;identity.admin" : "projects.read");
        principal.FindFirst("identity.permissions")!.GetDestinations().ShouldContain(OpenIddictConstants.Destinations.AccessToken);
    }

    [Fact]
    public async Task IdenticalReservedMappingAndProductMappingsAreEnforced()
    {
        using var store = factory.Services.CreateScope();
        using var provider = CreateProvider(store, new GlobalRoles(false), options =>
        {
            options.RequiredGlobalPermissionByScope["identity.admin"] = "identity.admin";
            options.RequiredGlobalPermissionByScope["projects.manage"] = "projects.manage";
            options.RequiredGlobalPermissionByScope["projects.read"] = "projects.read";
        });
        var principal = Principal(["identity.api", "identity.admin", "projects.read", "projects.manage"], ["identity.api", "identity.admin"]);

        await ApplyFilterAsync(provider, new OpenIddictRequest { GrantType = "authorization_code" }, principal);

        principal.GetScopes().ShouldBe(["identity.api", "projects.read"]);
        principal.GetResources().ShouldBe(["identity.api"]);
    }

    [Fact]
    public void WeakerReservedMappingFailsOptionsValidation()
    {
        using var store = factory.Services.CreateScope();
        using var provider = CreateProvider(store, new GlobalRoles(false), options =>
            options.RequiredGlobalPermissionByScope["identity.admin"] = "projects.read");

        Should.Throw<OptionsValidationException>(() => _ = provider.GetRequiredService<IOptions<RoleConfigurationOptions>>().Value);
    }

    [Fact]
    public async Task IssuerWithoutRolesPackageWithholdsTheReservedScopeAndAudience()
    {
        using var store = factory.Services.CreateScope();
        using var provider = CreateProvider(store, null);
        var principal = Principal(["identity.api", "identity.admin"], ["identity.api", "identity.admin"]);
        await ApplyFilterAsync(provider, new OpenIddictRequest { GrantType = "authorization_code" }, principal);

        principal.GetScopes().ShouldBe(["identity.api"]);
        principal.GetResources().ShouldBe(["identity.api"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReservedAudienceRequiresAdminScopeOnTheAccessToken(bool globalAdmin, bool downscopedRefresh)
    {
        using var store = factory.Services.CreateScope();
        using var provider = CreateProvider(store, new GlobalRoles(globalAdmin));
        var principal = Principal(downscopedRefresh ? ["identity.api", "identity.admin"] : ["identity.api"],
            ["identity.admin", "identity.api"]);
        var request = new OpenIddictRequest { GrantType = "refresh_token", Scope = downscopedRefresh ? "identity.api" : null };
        await ApplyFilterAsync(provider, request, principal);

        principal.GetResources().ShouldBe(["identity.api"]);
    }

    private static ClaimsPrincipal Principal(string[] scopes, string[] resources)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("identity.permissions", "projects.read;identity.admin").SetDestinations(OpenIddictConstants.Destinations.AccessToken)
        ], "test"));
        principal.SetScopes(scopes);
        principal.SetResources(resources);
        return principal;
    }

    private static ServiceProvider CreateProvider(IServiceScope store, IRoleAssignmentService? roles,
        Action<RoleConfigurationOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(store.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>());
        services.AddSingleton(store.ServiceProvider.GetRequiredService<IOpenIddictApplicationStore<OpenIddictApplication>>());
        GlobalPermissionScopeFilter.Register(services);
        if (roles is not null)
        {
            services.AddSingleton(roles);
            services.AddIdentityRoles(new ConfigurationBuilder().Build());
        }
        if (configure is not null) services.Configure(configure);
        return services.BuildServiceProvider();
    }

    private static async Task ApplyFilterAsync(IServiceProvider provider, OpenIddictRequest request, ClaimsPrincipal principal)
    {
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<OpenIddictServerOptions>>().Value;
        options.Handlers.Count(h => h.ServiceDescriptor.ServiceType == typeof(GlobalPermissionScopeFilter)).ShouldBe(1);
        var handler = scope.ServiceProvider.GetRequiredService<GlobalPermissionScopeFilter>();
        request.ClientId = "spa-client";
        var context = new OpenIddictServerEvents.ProcessSignInContext(new OpenIddictServerTransaction { Request = request })
        {
            Principal = principal,
            Response = new OpenIddictResponse()
        };
        await handler.HandleAsync(context);
    }

    private sealed class GlobalRoles(bool admin) : IRoleAssignmentService
    {
        public Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(admin ? ["identity.admin", "projects.read"] : ["projects.read"]);
        public Task AssignRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetUserRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
