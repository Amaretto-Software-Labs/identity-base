using System.Data;
using Identity.Base.Data;
using Identity.Base.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.Base.Features.Authentication.Passkeys;

internal enum ChangeStatus { Saved, Missing, Conflict, Limit, NoFallback }

internal sealed record PasskeyChange(ChangeStatus Status, PasskeySummary? Item = null, int Count = 0)
{
    internal static readonly PasskeyChange Conflict = new(ChangeStatus.Conflict);
    internal static readonly PasskeyChange Missing = new(ChangeStatus.Missing);
}

internal sealed record PasskeyOperation(ApplicationUser User, UserManager<ApplicationUser> Users, PasskeyRepository Keys);

internal interface IPasskeyUnitOfWork
{
    Task<PasskeyChange> ExecuteAsync(Guid userId, string? expectedStamp,
        Func<PasskeyOperation, Task<PasskeyChange>> change, CancellationToken cancellationToken);
}

// Keep the entire check/write/commit sequence in the execution strategy for retrying providers.
internal sealed class PasskeyUnitOfWork(AppDbContext context, IServiceScopeFactory scopes) : IPasskeyUnitOfWork
{
    public async Task<PasskeyChange> ExecuteAsync(Guid userId, string? expectedStamp,
        Func<PasskeyOperation, Task<PasskeyChange>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
            {
                // Each attempt must reload its own tracked entities, leaving the outer request intact.
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var db = services.GetRequiredService<AppDbContext>();
                var users = services.GetRequiredService<UserManager<ApplicationUser>>();
                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token)
                    : null;
                var user = await users.FindByIdAsync(userId.ToString());
                if (user is null) return PasskeyChange.Missing;
                if (expectedStamp is not null && user.SecurityStamp != expectedStamp) return PasskeyChange.Conflict;

                var result = await change(new(user, users, services.GetRequiredService<PasskeyRepository>()));
                if (result.Status != ChangeStatus.Saved) return result;
                await db.SaveChangesAsync(token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return result;
            }, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return PasskeyChange.Conflict;
        }
    }
}
