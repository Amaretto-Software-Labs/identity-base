namespace Identity.Base.Abstractions;

/// <summary>Checks the active managed client's own global grant of the reserved admin permission.</summary>
public interface IServicePrincipalAdminScopeGrant
{
    Task<bool> HasGrantAsync(string clientId, Guid subjectId, CancellationToken cancellationToken);
}
