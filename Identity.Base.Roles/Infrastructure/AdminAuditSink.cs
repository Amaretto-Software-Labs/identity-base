using System.Text.Json;
using Identity.Base.Logging;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;

namespace Identity.Base.Roles.Infrastructure;

internal sealed class AdminAuditSink(IRoleDbContext db) : IAdminAuditSink
{
    public async Task AppendAsync(string action, string actorSubject, Guid? actorId, Guid? targetId,
        object? details, CancellationToken cancellationToken)
    {
        var subject = details is null ? default : JsonSerializer.SerializeToElement(details);
        var target = subject.ValueKind == JsonValueKind.Object && subject.TryGetProperty("Id", out var id)
            ? id.ToString() : targetId?.ToString();
        db.AuditEntries.Add(new AuditEntry
        {
            Action = action,
            ActorUserId = actorId ?? Guid.Empty,
            TargetUserId = targetId,
            Metadata = JsonSerializer.Serialize(new { actorSubject, target })
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
