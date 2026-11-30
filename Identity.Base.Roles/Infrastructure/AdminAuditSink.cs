using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Identity.Base.Logging;
using Identity.Base.Roles.Abstractions;
using Identity.Base.Roles.Entities;

namespace Identity.Base.Roles.Infrastructure;

internal sealed class AdminAuditSink(IServiceScopeFactory scopes) : IAdminAuditSink
{
    public async Task AppendAsync(string action, Guid operationId, string actorSubject, Guid? actorId, Guid? targetId,
        object? details, CancellationToken cancellationToken)
    {
        var subject = details is null ? default : JsonSerializer.SerializeToElement(details);
        var target = subject.ValueKind == JsonValueKind.Object && subject.TryGetProperty("Id", out var id)
            ? id.ToString() : targetId?.ToString();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IRoleDbContext>();
        var request = details as AdminMutationAuditDetails;
        db.AuditEntries.Add(new AuditEntry
        {
            Action = action,
            ActorUserId = actorId ?? Guid.Empty,
            TargetUserId = targetId,
            Metadata = JsonSerializer.Serialize(new { operationId, actorSubject, target = request?.Target ?? target, operation = request?.Operation, status = request?.StatusCode })
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
