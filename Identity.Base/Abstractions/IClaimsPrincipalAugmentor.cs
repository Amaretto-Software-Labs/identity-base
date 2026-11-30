using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Identity.Base.Identity;

namespace Identity.Base.Abstractions;

public interface IClaimsPrincipalAugmentor
{
    /// <summary>Claims to clear from a refresh-token principal before any augmentor rebuilds it.</summary>
    IReadOnlyCollection<string> RecomputedClaimTypes => Array.Empty<string>();

    Task AugmentAsync(ApplicationUser user, ClaimsPrincipal principal, CancellationToken cancellationToken = default);
}
