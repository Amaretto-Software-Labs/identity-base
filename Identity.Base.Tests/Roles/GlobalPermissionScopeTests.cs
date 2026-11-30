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

public class GlobalPermissionScopeTests
{
    [Theory]
    [InlineData("authorize", false)]
    [InlineData("authorization_code", false)]
    [InlineData("refresh_token", false)]
    [InlineData("refresh_token", true)]
    [InlineData("client_credentials", false)]
    public async Task ProtectedScopeRequiresCurrentGlobalGrantForUserTokens(string stage, bool globalAdmin)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRoleAssignmentService>(new GlobalRoles(globalAdmin));
        services.AddIdentityRoles(new ConfigurationBuilder().Build());
        services.Configure<RoleConfigurationOptions>(o => o.RequiredGlobalPermissionByScope.Add("product.admin", "identity.admin"));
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
        principal.SetScopes("openid", "product.admin");
        var request = stage == "authorize" ? new OpenIddictRequest { ResponseType = "code" } : new OpenIddictRequest { GrantType = stage };
        var context = new OpenIddictServerEvents.ProcessSignInContext(new OpenIddictServerTransaction { Request = request })
        {
            Principal = principal,
            Response = new OpenIddictResponse()
        };

        await handler.HandleAsync(context);

        principal.HasScope("openid").ShouldBeTrue();
        principal.HasScope("product.admin").ShouldBe(globalAdmin || stage == "client_credentials");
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
