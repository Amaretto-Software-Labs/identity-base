using Microsoft.AspNetCore.Identity;

namespace Identity.Base.Identity;

public sealed class ApplicationUserPasskey : IdentityUserPasskey<Guid>
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");
}
