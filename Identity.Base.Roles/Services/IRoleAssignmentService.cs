using System.Threading;
using System.Threading.Tasks;

namespace Identity.Base.Roles.Services;

public interface IRoleAssignmentService
{
    Task AssignRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default);
    /// <summary>Apply only the additions and removals approved by the callback.
    /// Custom stores must implement this operation to support administrative role replacement.</summary>
    Task<bool> TryAssignRolesAsync(Guid userId, IEnumerable<string> roleNames,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<bool>> authorizeChanges,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<IReadOnlyList<string>> GetUserRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default);
}
