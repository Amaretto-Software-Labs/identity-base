using System.Linq;
using Identity.Base.Abstractions;
using Identity.Base.Identity;
using Identity.Base.Options;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Options;
using Identity.Base.Roles.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Identity.Base.OpenIddict;
using Identity.Base.OpenIddict.Handlers;

namespace Identity.Base.Roles.Configuration;

public static class ServiceCollectionExtensions
{
    public static IdentityRolesBuilder AddIdentityRoles(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<IServiceProvider, DbContextOptionsBuilder>? configureDbContext = null)
    {
        services.AddOptions<IdentityDbNamingOptions>();
        services.AddOptions<RoleConfigurationOptions>()
            .Bind(configuration.GetSection(RoleConfigurationOptions.SectionName))
            .Validate(o => o.Definitions.All(d => !string.IsNullOrWhiteSpace(d.Name)), "Role definitions must include a name.")
            .Validate(o => !o.RequiredGlobalPermissionByScope.TryGetValue(IdentityAdminScope.Name, out var permission)
                || string.Equals(permission, IdentityAdminScope.Name, StringComparison.OrdinalIgnoreCase),
                "The identity.admin scope requires the identity.admin global permission.")
            .ValidateOnStart();

        services.AddOptions<PermissionCatalogOptions>()
            .Bind(configuration.GetSection(PermissionCatalogOptions.SectionName))
            .Validate(o => o.Definitions.All(d => !string.IsNullOrWhiteSpace(d.Name)), "Permission definitions must include a name.")
            .ValidateOnStart();

        services.TryAddScoped<IGlobalUserScopePolicy, GlobalUserScopePolicy>();
        GlobalPermissionScopeFilter.Register(services);
        services.TryAddScoped<global::Identity.Base.Logging.AdminMutationAudit>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<global::Identity.Base.Logging.IAdminAuditSink, Infrastructure.AdminAuditSink>());
        services.TryAddScoped<IRoleSeeder, RoleSeeder>();
        services.TryAddScoped<IRoleAssignmentService, RoleAssignmentService>();
        services.TryAddScoped<IPermissionResolver, CompositePermissionResolver>();
        services.TryAddScoped<IPermissionClaimFormatter, DefaultPermissionClaimFormatter>();
        services.TryAddSingleton<IdentityBaseSeedCallbacks>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUserCreationListener, DefaultUserRoleAssignmentListener>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIdentitySeedRoleAssignmentHandler, Infrastructure.IdentitySeedRoleAssignmentHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IClaimsPrincipalAugmentor, PermissionClaimsAugmentor>());

        var builder = new IdentityRolesBuilder(services);

        if (configureDbContext is not null)
        {
            builder.AddDbContext<IdentityRolesDbContext>(configureDbContext);
        }

        return builder;
    }

    public static async Task SeedIdentityRolesAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var seeder = scope.ServiceProvider.GetService<IRoleSeeder>();
        if (seeder is null)
        {
            return;
        }

        await seeder.SeedAsync(cancellationToken).ConfigureAwait(false);
    }

}
