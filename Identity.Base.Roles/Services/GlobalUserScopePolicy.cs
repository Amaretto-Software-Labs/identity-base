using Identity.Base.OpenIddict;
using Identity.Base.Roles.Options;
using Microsoft.Extensions.Options;

namespace Identity.Base.Roles.Services;

internal sealed class GlobalUserScopePolicy(IRoleAssignmentService assignments, IOptions<RoleConfigurationOptions> options)
    : IGlobalUserScopePolicy
{
    public IReadOnlyDictionary<string, string> RequiredGlobalPermissionByScope => options.Value.RequiredGlobalPermissionByScope;

    public Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken) =>
        assignments.GetEffectivePermissionsAsync(userId, cancellationToken);
}
