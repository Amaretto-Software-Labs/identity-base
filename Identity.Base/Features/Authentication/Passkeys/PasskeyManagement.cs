using Identity.Base.Features.Authentication.External;
using Identity.Base.Identity;
using Identity.Base.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Identity.Base.Features.Authentication.Passkeys;

internal sealed class PasskeyManagement(
    UserManager<ApplicationUser> users,
    IAuthenticationSchemeProvider schemes,
    IPasskeyUnitOfWork work,
    IExternalAuthenticationProviderRegistry providers,
    IOptions<PasskeyOptions> options)
{
    public Task<bool> HasFallbackAsync(ApplicationUser user) => HasFallbackAsync(user, users);

    private async Task<bool> HasFallbackAsync(ApplicationUser user, UserManager<ApplicationUser> manager)
    {
        if (await manager.HasPasswordAsync(user)) return true;

        foreach (var login in await manager.GetLoginsAsync(user))
        {
            if (providers.HasScheme(login.LoginProvider) && await schemes.GetSchemeAsync(login.LoginProvider) is not null) return true;
        }

        return false;
    }

    public Task<PasskeyChange> AddAsync(ApplicationUser account, UserPasskeyInfo credential, CancellationToken token) =>
        work.ExecuteAsync(account.Id, account.SecurityStamp, async operation =>
        {
            var (user, manager, repository) = operation;
            if (!await HasFallbackAsync(user, manager)) return new(ChangeStatus.NoFallback);
            if ((await repository.ForUserAsync(user.Id, token)).Count >= options.Value.MaxPasskeysPerUser)
                return new(ChangeStatus.Limit);
            if (await repository.FindAsync(credential.CredentialId, token) is not null)
                return PasskeyChange.Conflict;

            var saved = await manager.AddOrUpdatePasskeyAsync(user, credential);
            if (!saved.Succeeded) return PasskeyChange.Conflict;
            var row = await repository.FindAsync(credential.CredentialId, token);
            return new(ChangeStatus.Saved, PasskeyRepository.Summary(row!));
        }, token);

    public Task<PasskeyChange> RenameAsync(ApplicationUser account, Guid id, PasskeyRenameRequest request, CancellationToken token) =>
        work.ExecuteAsync(account.Id, account.SecurityStamp, async operation =>
        {
            var (user, _, repository) = operation;
            var row = await repository.FindAsync(user.Id, id, token);
            if (row is null) return PasskeyChange.Missing;
            if (row.ConcurrencyStamp != request.ConcurrencyStamp) return PasskeyChange.Conflict;
            row.Data.Name = request.Name.Trim();
            return new(ChangeStatus.Saved);
        }, token);

    public Task<PasskeyChange> RemoveAsync(ApplicationUser account, Guid id, string stamp, CancellationToken token) =>
        work.ExecuteAsync(account.Id, account.SecurityStamp, async operation =>
        {
            var (user, manager, repository) = operation;
            var row = await repository.FindAsync(user.Id, id, token);
            if (row is null) return PasskeyChange.Missing;
            if (row.ConcurrencyStamp != stamp) return PasskeyChange.Conflict;
            if (!await HasFallbackAsync(user, manager)) return new(ChangeStatus.NoFallback);
            repository.Remove([row]);
            return new(ChangeStatus.Saved);
        }, token);

    public Task<PasskeyChange> RevokeAllAsync(Guid id, CancellationToken token)
    {
        string? appliedStamp = null;
        var count = 0;
        return work.ExecuteAsync(id, null, async operation =>
        {
            var (user, manager, repository) = operation;
            // A retry after a lost commit acknowledgement must preserve the initial count.
            if (appliedStamp is not null && user.SecurityStamp == appliedStamp)
                return new(ChangeStatus.Saved, Count: count);

            var rows = await repository.ForUserAsync(user.Id, token);
            if (rows.Count == 0) return new(ChangeStatus.Saved);
            repository.Remove(rows);
            if (!(await manager.UpdateSecurityStampAsync(user)).Succeeded) return PasskeyChange.Conflict;

            appliedStamp = user.SecurityStamp;
            count = rows.Count;
            return new(ChangeStatus.Saved, Count: count);
        }, token);
    }
}
