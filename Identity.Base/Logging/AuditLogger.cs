using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Identity.Base.Logging;

public interface IAuditLogger
{
    Task LogAsync(string eventType, Guid userId, object? details = null, CancellationToken cancellationToken = default);

    Task LogAnonymousAsync(string eventType, object? details = null, CancellationToken cancellationToken = default);
}

public static class AuditEventTypes
{
    public const string PasskeyAdded = "passkey.added";
    public const string PasskeyRenamed = "passkey.renamed";
    public const string PasskeyRemoved = "passkey.removed";
    public const string PasskeyVerified = "passkey.verified";
    public const string PasskeyFailed = "passkey.failed";
    public const string AdminPasskeysRevoked = "admin.user.passkeys-revoked";
    public const string MfaEnabled = "mfa.enabled";
    public const string MfaDisabled = "mfa.disabled";
    public const string MfaChallengeSent = "mfa.challenge.sent";
    public const string MfaRecoveryCodesRegenerated = "mfa.recovery.regenerated";
    public const string MfaVerified = "mfa.verified";
    public const string ProfileUpdated = "profile.updated";
    public const string ExternalLinked = "external.linked";
    public const string ExternalUnlinked = "external.unlinked";
    public const string ExternalLogin = "external.login";
    public const string AdminUserCreated = "admin.user.created";
    public const string AdminUserUpdated = "admin.user.updated";
    public const string AdminUserLocked = "admin.user.locked";
    public const string AdminUserUnlocked = "admin.user.unlocked";
    public const string AdminUserPasswordReset = "admin.user.password-reset";
    public const string AdminUserMfaReset = "admin.user.mfa-reset";
    public const string AdminUserConfirmationResent = "admin.user.confirmation-resent";
    public const string AdminUserDeleted = "admin.user.deleted";
    public const string AdminUserRestored = "admin.user.restored";
    public const string AdminUserRolesUpdated = "admin.user.roles-updated";
    public const string AdminRoleCreated = "admin.role.created";
    public const string AdminRoleUpdated = "admin.role.updated";
    public const string AdminRoleDeleted = "admin.role.deleted";
    public const string AdminServicePrincipalCreated = "admin.service-principal.created";
    public const string AdminServicePrincipalUpdated = "admin.service-principal.updated";
    public const string AdminServicePrincipalDisabled = "admin.service-principal.disabled";
    public const string AdminServicePrincipalRestored = "admin.service-principal.restored";
    public const string AdminServicePrincipalRolesUpdated = "admin.service-principal.roles-updated";
    public const string AdminServicePrincipalCredentialIssued = "admin.service-principal.credential-issued";
    public const string AdminServicePrincipalCredentialRevoked = "admin.service-principal.credential-revoked";
    public const string AdminServicePrincipalCredentialsRevoked = "admin.service-principal.credentials-revoked";
    public const string PasswordChanged = "password.changed";
}

internal sealed class AuditLogger(ILogger<AuditLogger> logger, IHttpContextAccessor http, AdminMutationAudit mutations) : IAuditLogger
{
    public Task LogAsync(string eventType, Guid userId, object? details = null, CancellationToken cancellationToken = default) =>
        WriteAsync(eventType, userId, details, cancellationToken);

    public Task LogAnonymousAsync(string eventType, object? details = null, CancellationToken cancellationToken = default) =>
        WriteAsync(eventType, null, details, cancellationToken);

    private async Task WriteAsync(string eventType, Guid? target, object? details, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var principal = http.HttpContext?.User;
        var subject = principal?.FindFirstValue("sub") ?? principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (eventType.StartsWith("admin.", StringComparison.Ordinal))
        {
            var context = http.HttpContext ?? throw new InvalidOperationException("Administrative audit requires a request.");
            await mutations.AppendAsync(context, eventType, target, details, cancellationToken);
        }

        logger.LogInformation("Audit event {EventType} by {ActorSubject} for {TargetId} {@Details}", eventType, subject, target, details);
    }
}
