using System.Net;
using System.Net.Http.Headers;
using Identity.Base.Identity;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Authorization;
using Identity.Base.Organizations.Claims;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Domain;
using Identity.Base.Organizations.Options;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Claims;
using Identity.Base.Roles.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using Shouldly;

namespace Identity.Base.Tests.Organizations;

public class OrganizationOwnerAdminScopeTests(OrganizationApiFactory host) : IClassFixture<OrganizationApiFactory>
{
    [Fact]
    public async Task OwnerWithStoredAdminGrant_CannotObtainAdminScopeUnderDefaultPolicy()
    {
        const string admin = "identity.admin";
        const string password = "StrongPass!2345";
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<IConfiguration>()["Roles:RequiredGlobalPermissionByScope:identity.admin"].ShouldBeNull();

        var email = $"org-owner-{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser { Email = email, UserName = email, EmailConfirmed = true };
        (await services.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user, password)).Succeeded.ShouldBeTrue();

        var organization = await services.GetRequiredService<IOrganizationService>().CreateAsync(
            new OrganizationCreateRequest { Slug = $"org-{Guid.NewGuid():N}", DisplayName = "Scope test" });
        var db = services.GetRequiredService<OrganizationDbContext>();
        var ownerName = services.GetRequiredService<IOptions<OrganizationRoleOptions>>().Value.OwnerRoleName;
        var owner = await db.OrganizationRoles.SingleAsync(role => role.OrganizationId == Guid.Empty && role.Name == ownerName);
        await services.GetRequiredService<IOrganizationMembershipService>().AddMemberAsync(
            new OrganizationMembershipRequest { OrganizationId = organization.Id, UserId = user.Id, RoleIds = [owner.Id] });

        var catalog = services.GetRequiredService<IRoleDbContext>();
        var adminId = await catalog.Permissions.Where(permission => permission.Name == admin).Select(permission => permission.Id).SingleAsync();
        // Represent a grant stored before the reserved permission rule was introduced.
        db.OrganizationRolePermissions.Add(new OrganizationRolePermission
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, RoleId = owner.Id,
            PermissionId = adminId, TenantId = organization.TenantId, CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var roles = services.GetRequiredService<IRoleAssignmentService>();
        (await roles.GetEffectivePermissionsAsync(user.Id)).ShouldNotContain(admin);
        host.Server.PreserveExecutionContext = true;
        using var activeOrg = services.GetRequiredService<IOrganizationContextAccessor>().BeginScope(
            new OrganizationContext(organization.Id, organization.TenantId, organization.Slug, organization.DisplayName, organization.Metadata));
        var tokens = await host.CreateTokensAsync(email, password, scope: "openid offline_access identity.api identity.admin");
        var validator = services.GetRequiredService<OpenIddictValidationService>();
        var principal = await validator.ValidateAccessTokenAsync(tokens.AccessToken);
        principal.GetClaim(OrganizationClaimTypes.OrganizationId).ShouldBe(organization.Id.ToString("D"));
        principal.HasPermission(UserOrganizationPermissions.OrganizationMembersManage).ShouldBeTrue();
        principal.HasPermission(admin).ShouldBeFalse();
        principal.HasScope("identity.api").ShouldBeTrue();
        principal.HasScope(admin).ShouldBeFalse();
        principal.GetAudiences().ShouldNotContain(admin);

        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var denied = await client.GetAsync("/admin/users");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
