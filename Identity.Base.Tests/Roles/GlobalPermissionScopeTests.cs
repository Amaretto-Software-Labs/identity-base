using System.Security.Claims;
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
    [InlineData("refresh_token", true)]
    [InlineData("client_credentials", false)]
    [InlineData("refresh_token", false, true)]
    [InlineData("authorization_code", false, false, true)]
    public async Task ProtectedScopeRequiresCurrentGlobalGrantForUserTokens(string stage, bool globalAdmin,
        bool boundToAdminOnly = false, bool requestsAdminOnly = false)
    {
        var services = new ServiceCollection();
        using var store = factory.Services.CreateScope();
        services.AddSingleton(store.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>());
        services.AddSingleton<IRoleAssignmentService>(new GlobalRoles(globalAdmin));
        services.AddIdentityRoles(new ConfigurationBuilder().Build());
        services.Configure<RoleConfigurationOptions>(o => o.RequiredGlobalPermissionByScope.Add("identity.admin", "identity.admin"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<OpenIddictServerOptions>>().Value;
        var descriptor = options.Handlers.Single(h => h.ServiceDescriptor.ServiceType.Name == "GlobalPermissionScopeFilter");
        var handler = (IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>)
            scope.ServiceProvider.GetRequiredService(descriptor.ServiceDescriptor.ServiceType);

        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("identity.permissions", "identity.admin")
        ], "test"));
        principal.SetScopes("openid", "identity.api", "identity.admin");
        principal.SetResources(boundToAdminOnly ? ["identity.admin"] : new[] { "identity.api", "identity.admin" });
        var request = stage == "authorize" ? new OpenIddictRequest { ResponseType = "code" } : new OpenIddictRequest { GrantType = stage };
        if (requestsAdminOnly)
        {
            request.Resources = ["identity.admin"];
        }
        var context = new OpenIddictServerEvents.ProcessSignInContext(new OpenIddictServerTransaction { Request = request })
        {
            Principal = principal,
            Response = new OpenIddictResponse()
        };

        await handler.HandleAsync(context);

        principal.HasScope("openid").ShouldBeTrue();
        var keepsAdmin = globalAdmin || stage == "client_credentials";
        principal.HasScope("identity.admin").ShouldBe(keepsAdmin);
        principal.HasResource("identity.admin").ShouldBe(keepsAdmin);
        principal.HasResource("identity.api").ShouldBe(!boundToAdminOnly && !requestsAdminOnly);
    }

    private sealed class GlobalRoles(bool admin) : IRoleAssignmentService
    {
        public Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(admin ? ["identity.admin"] : []);
        public Task AssignRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetUserRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
