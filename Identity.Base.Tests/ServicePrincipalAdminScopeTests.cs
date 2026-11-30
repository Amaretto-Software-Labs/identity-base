using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Identity.Base.Abstractions;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;
using Identity.Base.ServicePrincipals.Options;
using Identity.Base.ServicePrincipals.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenIddict.Abstractions;
using Shouldly;

namespace Identity.Base.Tests;

public sealed class ServicePrincipalAdminScopeTests(IdentityApiFactory factory) : IClassFixture<IdentityApiFactory>
{
    private const string ProductScope = "projects.read";
    private const string ProductAudience = "projects-api";

    [Fact]
    public async Task ManagedClientAdminScopeFollowsItsOwnCurrentGlobalRoleGrants()
    {
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.PostConfigure<ServicePrincipalOptions>(options =>
            {
                options.AllowedScopes.Add(IdentityAdminScope.Name);
                options.AllowedScopes.Add(ProductScope);
            })));
        using var client = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ServicePrincipalService>();
        var db = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var scopeManager = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();
        await scopeManager.CreateAsync(new OpenIddictScopeDescriptor { Name = ProductScope, Resources = { ProductAudience } });
        var machine = await service.CreateAsync("Scope test machine", default);
        var credential = await service.IssueCredentialAsync(machine.Id, "test", null, default);

        var permission = await db.Permissions.SingleAsync(item => item.Name == IdentityAdminScope.Name);
        var role = new Role { Name = $"MachineRole-{Guid.NewGuid():N}" };
        db.Roles.Add(role);
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = permission.Id });
        // User IDs and service principal IDs belong to separate stores, even when their GUIDs match.
        db.UserRoles.Add(new UserRole { UserId = machine.Id, RoleId = role.Id });
        await db.SaveChangesAsync();

        await AssertTokenAsync(client, machine.ClientId, credential.Secret, expectsAdmin: false);
        var assigned = new ServicePrincipalRole { ServicePrincipalId = machine.Id, RoleId = role.Id };
        db.ServicePrincipalRoles.Add(assigned);
        await db.SaveChangesAsync();
        await AssertTokenAsync(client, machine.ClientId, credential.Secret, expectsAdmin: true);
        await AssertTokenAsync(client, machine.ClientId, credential.Secret, expectsAdmin: false, requestedScope: "identity.api");

        var grantCheck = scope.ServiceProvider.GetRequiredService<IServicePrincipalAdminScopeGrant>();
        (await grantCheck.HasGrantAsync("test-client", machine.Id, default)).ShouldBeFalse();
        (await grantCheck.HasGrantAsync(machine.ClientId, Guid.NewGuid(), default)).ShouldBeFalse();

        db.ServicePrincipalRoles.Remove(assigned);
        await db.SaveChangesAsync();
        await AssertTokenAsync(client, machine.ClientId, credential.Secret, expectsAdmin: false);
        await AssertTokenAsync(client, "test-client", "test-secret", expectsAdmin: false, requestedScope: "identity.api identity.admin");
    }

    [Fact]
    public async Task AdminGrantStillRequiresClientScopePermission()
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ServicePrincipalService>();
        var db = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var machine = await service.CreateAsync("Product-only client", default);
        var credential = await service.IssueCredentialAsync(machine.Id, "test", null, default);
        var adminRole = await db.Roles.SingleAsync(role => role.Name == "IdentityAdmin");
        db.ServicePrincipalRoles.Add(new ServicePrincipalRole { ServicePrincipalId = machine.Id, RoleId = adminRole.Id });
        await db.SaveChangesAsync();

        using var response = await RequestTokenAsync(client, machine.ClientId, credential.Secret, "identity.api identity.admin");
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var error = await response.Content.ReadFromJsonAsync<JsonDocument>();
        error!.RootElement.GetProperty("error").GetString().ShouldBe(OpenIddictConstants.Errors.InvalidRequest);
        await AssertTokenAsync(client, machine.ClientId, credential.Secret, expectsAdmin: false, requestedScope: "identity.api");
    }

    private static async Task<HttpResponseMessage> RequestTokenAsync(HttpClient client, string clientId, string secret, string requestedScope)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OpenIddictConstants.GrantTypes.ClientCredentials,
                ["scope"] = requestedScope
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));

        return await client.SendAsync(request);
    }

    private static async Task AssertTokenAsync(HttpClient client, string clientId, string secret, bool expectsAdmin,
        string requestedScope = "identity.api identity.admin " + ProductScope)
    {
        using var response = await RequestTokenAsync(client, clientId, secret, requestedScope);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var payload = await response.Content.ReadFromJsonAsync<JsonDocument>();
        var jwt = new JsonWebToken(payload!.RootElement.GetProperty("access_token").GetString()!);
        var scopes = jwt.Claims.Where(claim => claim.Type == OpenIddictConstants.Claims.Scope)
            .SelectMany(claim => claim.Value.Split(' ')).ToArray();
        scopes.ShouldContain("identity.api");
        scopes.Contains(IdentityAdminScope.Name).ShouldBe(expectsAdmin);
        var expectsProduct = requestedScope.Split(' ').Contains(ProductScope);
        scopes.Contains(ProductScope).ShouldBe(expectsProduct);
        jwt.Audiences.Contains(ProductAudience).ShouldBe(expectsProduct);
        jwt.Audiences.ShouldContain("identity.api");
        jwt.Audiences.Contains(IdentityAdminScope.Name).ShouldBe(expectsAdmin);
    }
}
