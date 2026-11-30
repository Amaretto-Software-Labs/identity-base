using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Identity.Base.Identity;
using Identity.Base.Roles.Services;
using Identity.Base.Organizations.Claims;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Domain;
using Identity.Base.Organizations.Services;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Options;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using Shouldly;
using Xunit;
using Identity.Base.Tests.Organizations;

namespace Identity.Base.Tests;

public class RefreshTokenAugmentorTests : IClassFixture<OrganizationApiFactory>
{
    private readonly OrganizationApiFactory _factory;

    public RefreshTokenAugmentorTests(OrganizationApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RefreshToken_ReappliesMembershipAugmentor_ToIncludeNewOrganization()
    {
        // Arrange: seed user and obtain tokens
        const string email = "refresh-aug@example.com";
        const string password = "StrongPass!2345";

        await SeedUserAsync(email, password);

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        client.BaseAddress ??= new Uri("https://localhost");

        var token = await _factory.CreateTokensAsync(email, password, scope: "openid profile email offline_access");
        token.RefreshToken.ShouldNotBeNullOrWhiteSpace();

        // Act: create organization membership AFTER token issuance
        Guid userId;
        Guid createdOrgId = Guid.Empty;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user.ShouldNotBeNull();
            userId = user!.Id;

            var orgDb = scope.ServiceProvider.GetRequiredService<OrganizationDbContext>();
            var orgService = scope.ServiceProvider.GetRequiredService<IOrganizationService>();
            var membershipService = scope.ServiceProvider.GetRequiredService<IOrganizationMembershipService>();

            var org = await orgService.CreateAsync(new OrganizationCreateRequest
            {
                Slug = $"test-{Guid.NewGuid():N}".Substring(0, 12),
                DisplayName = $"Test Org {Guid.NewGuid():N}"
            });
            createdOrgId = org.Id;

            // Assign default owner role so user has user.organizations.* permissions
            var ownerRoleName = scope.ServiceProvider.GetRequiredService<IOptions<OrganizationRoleOptions>>()
                .Value.OwnerRoleName;
            var ownerRoleId = await orgDb.OrganizationRoles
                .AsNoTracking()
                .Where(r => r.OrganizationId == Guid.Empty && r.Name == ownerRoleName)
                .Select(r => r.Id)
                .FirstOrDefaultAsync();
            ownerRoleId.ShouldNotBe(Guid.Empty);

            await membershipService.AddMemberAsync(new OrganizationMembershipRequest
            {
                OrganizationId = org.Id,
                UserId = userId,
                RoleIds = new[] { ownerRoleId }
            });

            await orgDb.SaveChangesAsync();
        }

        // Assert: user-scoped org endpoint succeeds without X-Organization-Id using the refreshed token
        var refreshed = await RefreshTokenAsync(client, token.RefreshToken!);
        refreshed.AccessToken.ShouldNotBeNull();
        refreshed.RefreshToken.ShouldNotBeNull();
        using var orgReq = new HttpRequestMessage(HttpMethod.Get, $"/users/me/organizations/{createdOrgId}");
        orgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        using var orgRes = await client.SendAsync(orgReq);
        orgRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var orgJson = await orgRes.Content.ReadFromJsonAsync<JsonDocument>();
        orgJson.ShouldNotBeNull();
        var returnedId = orgJson!.RootElement.GetProperty("id").GetString();
        returnedId.ShouldBe(createdOrgId.ToString("D"));
    }

    [Fact]
    public async Task RefreshToken_RemovesMembershipClaimWhenLastMembershipIsRevoked()
    {
        const string email = "refresh-last-membership@example.com";
        const string password = "StrongPass!2345";
        await SeedUserAsync(email, password);
        using var scope = _factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var user = await services.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
        var organization = await services.GetRequiredService<IOrganizationService>().CreateAsync(
            new OrganizationCreateRequest { Slug = $"test-{Guid.NewGuid():N}", DisplayName = "Membership refresh" });
        var memberships = services.GetRequiredService<IOrganizationMembershipService>();
        await memberships.AddMemberAsync(new OrganizationMembershipRequest { OrganizationId = organization.Id, UserId = user!.Id });

        var issued = await _factory.CreateTokensAsync(email, password, scope: "openid offline_access identity.api");
        using var before = JsonDocument.Parse(JwtTestUtilities.Base64UrlDecode(issued.AccessToken.Split('.')[1]));
        before.RootElement.GetProperty(OrganizationClaimTypes.OrganizationMemberships).GetString().ShouldBe(organization.Id.ToString("D"));
        await memberships.RemoveMemberAsync(organization.Id, user.Id);

        using var client = _factory.CreateClient();
        var renewed = await RefreshTokenAsync(client, issued.RefreshToken!);
        using var after = JsonDocument.Parse(JwtTestUtilities.Base64UrlDecode(renewed.AccessToken!.Split('.')[1]));
        after.RootElement.TryGetProperty(OrganizationClaimTypes.OrganizationMemberships, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task PermissionsEndpoint_WithHeader_BeforeRefresh_ReturnsForbidden()
    {
        // Arrange: seed user and obtain initial tokens
        const string email = "header-before-refresh@example.com";
        const string password = "StrongPass!2345";
        await SeedUserAsync(email, password);

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        client.BaseAddress ??= new Uri("https://localhost");

        var token = await _factory.CreateTokensAsync(email, password, scope: "openid profile email offline_access");

        Guid createdOrgId = Guid.Empty;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user.ShouldNotBeNull();

            var orgDb = sp.GetRequiredService<OrganizationDbContext>();
            var orgService = sp.GetRequiredService<IOrganizationService>();
            var membershipService = sp.GetRequiredService<IOrganizationMembershipService>();
            var ownerRoleName = sp.GetRequiredService<IOptions<OrganizationRoleOptions>>().Value.OwnerRoleName;

            var org = await orgService.CreateAsync(new OrganizationCreateRequest
            {
                Slug = $"test-{Guid.NewGuid():N}".Substring(0, 12),
                DisplayName = "Test Org"
            });
            createdOrgId = org.Id;

            var ownerRoleId = await orgDb.OrganizationRoles
                .AsNoTracking()
                .Where(r => r.OrganizationId == Guid.Empty && r.Name == ownerRoleName)
                .Select(r => r.Id)
                .FirstOrDefaultAsync();
            ownerRoleId.ShouldNotBe(Guid.Empty);

            await membershipService.AddMemberAsync(new OrganizationMembershipRequest
            {
                OrganizationId = org.Id,
                UserId = user!.Id,
                RoleIds = new[] { ownerRoleId }
            });

            await orgDb.SaveChangesAsync();
        }

        // Act: Call /users/me/permissions with the X-Organization-Id header using the original (pre-refresh) token
        using var me = new HttpRequestMessage(HttpMethod.Get, "/users/me/permissions");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        me.Headers.Add("X-Organization-Id", createdOrgId.ToString("D"));

        using var meResponse = await client.SendAsync(me);

        // Assert: middleware denies due to missing org:memberships claim in the original token
        meResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RefreshToken_DropsAdminPermissionAfterAssignmentIsRevoked()
    {
        const string email = "refresh-revoked-admin@example.com";
        const string password = "StrongPass!2345";
        await SeedUserAsync(email, password);
        using var scope = _factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleAssignmentService>();
        await roles.AssignRolesAsync(user!.Id, ["IdentityAdmin"]);
        var tokens = await _factory.CreateTokensAsync(email, password, scope: "openid offline_access identity.api identity.admin");

        var validator = scope.ServiceProvider.GetRequiredService<OpenIddictValidationService>();
        var granted = await validator.ValidateAccessTokenAsync(tokens.AccessToken);
        granted.HasScope("identity.admin").ShouldBeTrue();
        granted.GetAudiences().ShouldContain("identity.admin");

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var before = await client.GetAsync("/admin/organizations");
        before.StatusCode.ShouldBe(HttpStatusCode.OK);

        await roles.AssignRolesAsync(user.Id, []);
        client.DefaultRequestHeaders.Authorization = null;
        var renewed = await RefreshTokenAsync(client, tokens.RefreshToken!);
        var downgraded = await validator.ValidateAccessTokenAsync(renewed.AccessToken!);
        downgraded.HasScope("identity.admin").ShouldBeFalse();
        downgraded.GetAudiences().ShouldNotContain("identity.admin");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.AccessToken);
        using var after = await client.GetAsync("/admin/organizations");
        after.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RefreshToken_IsRejected_WhenUserIsLockedOut()
    {
        const string email = "refresh-locked@example.com";
        const string password = "StrongPass!2345";
        await SeedUserAsync(email, password);
        var token = await _factory.CreateTokensAsync(email, password, scope: "openid profile email offline_access");

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user.ShouldNotBeNull();
            (await userManager.SetLockoutEnabledAsync(user!, true)).Succeeded.ShouldBeTrue();
            (await userManager.SetLockoutEndDateAsync(user!, DateTimeOffset.UtcNow.AddHours(1))).Succeeded.ShouldBeTrue();
        }

        using var client = _factory.CreateClient();
        client.BaseAddress ??= new Uri("https://localhost");
        using var response = await SendRefreshTokenAsync(client, token.RefreshToken!);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadFromJsonAsync<JsonDocument>();
        payload!.RootElement.GetProperty("error").GetString().ShouldBe(OpenIddictConstants.Errors.InvalidGrant);
    }

    [Fact]
    public async Task RefreshToken_IsRejected_WhenSecurityStampChanges()
    {
        const string email = "refresh-stamp@example.com";
        const string password = "StrongPass!2345";
        await SeedUserAsync(email, password);
        var token = await _factory.CreateTokensAsync(email, password, scope: "openid profile email offline_access");

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            user.ShouldNotBeNull();
            (await userManager.UpdateSecurityStampAsync(user!)).Succeeded.ShouldBeTrue();
        }

        using var client = _factory.CreateClient();
        client.BaseAddress ??= new Uri("https://localhost");
        using var response = await SendRefreshTokenAsync(client, token.RefreshToken!);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var payload = await response.Content.ReadFromJsonAsync<JsonDocument>();
        payload!.RootElement.GetProperty("error").GetString().ShouldBe(OpenIddictConstants.Errors.InvalidGrant);
    }


    private static async Task<(string? AccessToken, string? RefreshToken)> RefreshTokenAsync(HttpClient client, string refreshToken)
    {
        using var response = await SendRefreshTokenAsync(client, refreshToken);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        using var json = JsonDocument.Parse(payload);
        json.ShouldNotBeNull();
        var access = json.RootElement.GetProperty("access_token").GetString();
        var refresh = json.RootElement.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        return (access, refresh);
    }

    private static async Task<HttpResponseMessage> SendRefreshTokenAsync(HttpClient client, string refreshToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                [OpenIddictConstants.Parameters.ClientId] = "spa-client"
            })
        };

        return await client.SendAsync(request);
    }

    private async Task SeedUserAsync(string email, string password)
    {
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                Email = email,
                UserName = email,
                EmailConfirmed = true,
                DisplayName = "Refresh Flow User"
            };

            var result = await userManager.CreateAsync(user, password);
            result.Succeeded.ShouldBeTrue();
        }
        else if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await userManager.UpdateAsync(user);
        }
    }


}
