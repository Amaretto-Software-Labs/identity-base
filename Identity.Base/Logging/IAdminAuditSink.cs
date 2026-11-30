namespace Identity.Base.Logging;

public interface IAdminAuditSink
{
    Task AppendAsync(string action, Guid operationId, string actorSubject, Guid? actorId, Guid? targetId, object? details, CancellationToken cancellationToken);
}
