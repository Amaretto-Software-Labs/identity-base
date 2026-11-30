using Shouldly;
using Identity.Base.Identity;
using Identity.Base.Organizations.Abstractions;
using Identity.Base.Organizations.Data;
using Identity.Base.Organizations.Extensions;
using Identity.Base.Organizations.Services;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Identity.Base.Organizations.Tests;

public class ServiceRegistrationTests
{
    [Theory]
    [InlineData("AssignablePermissions:0", " identity.ADMIN ")]
    [InlineData("AssignablePermissions:0", "reports.read IDENTITY.ADMIN")]
    [InlineData("DefaultRoles:0:Permissions:0", "Identity.Admin")]
    public void OrganizationStartupRejectsReservedPermission(string optionPath, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Organizations:RoleOptions:{optionPath}"] = value
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddIdentityBaseOrganizations();
        using var provider = services.BuildServiceProvider();

        var exception = Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        exception.Message.ShouldContain("identity.admin");
    }

    [Fact]
    public void AddIdentityBaseOrganizations_AddsExpectedDescriptors()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new IdentityBaseModelCustomizationOptions());
        services.AddSingleton(new IdentityBaseSeedCallbacks());

        services.AddIdentityBaseOrganizations((_, options) =>
            options.UseInMemoryDatabase("test"));

        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IOrganizationService));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IOrganizationMembershipService));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IOrganizationRoleService));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IPermissionClaimFormatter)
                                             && descriptor.ImplementationType == typeof(OrganizationClaimFormatter));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(DbContextOptions<OrganizationDbContext>));
    }
}
