using System.Threading;
using System.Threading.Tasks;

namespace Identity.Base.Roles.Services;

public interface IRoleAssignmentService
{
    Task AssignRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default);
    /// <summary>Add configured roles without replacing any pre-existing assignments.</summary>
    Task AddRolesAsync(Guid userId, IEnumerable<string> roleNames, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The role store must support additive grants.");

    /// <summary>Apply only the additions and removals approved by the callback.
    /// Custom stores must implement this operation to support administrative role replacement.</summary>
    Task<bool> TryAssignRolesAsync(Guid userId, IEnumerable<string> roleNames,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<bool>> authorizeChanges,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<IReadOnlyList<string>> GetUserRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default);
}
