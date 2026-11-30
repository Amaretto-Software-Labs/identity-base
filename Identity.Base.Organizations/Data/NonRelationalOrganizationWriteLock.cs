using Microsoft.EntityFrameworkCore;

namespace Identity.Base.Organizations.Data;

internal static class NonRelationalOrganizationWriteLock
{
    // EF InMemory provides no transaction for validating and committing a membership or role change.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async ValueTask<IDisposable?> AcquireAsync(OrganizationDbContext db, CancellationToken cancellationToken)
    {
        if (db.Database.IsRelational()) return null;
        await Gate.WaitAsync(cancellationToken);
        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        public void Dispose() => Gate.Release();
    }
}
