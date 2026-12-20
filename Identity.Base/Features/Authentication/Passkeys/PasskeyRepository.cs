using Identity.Base.Data;
using Identity.Base.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Identity.Base.Features.Authentication.Passkeys;

internal sealed class PasskeyRepository(AppDbContext db)
{
    public Task<List<ApplicationUserPasskey>> ForUserAsync(Guid userId, CancellationToken token) =>
        db.UserPasskeys.Where(row => row.UserId == userId).OrderBy(row => row.CreatedAt).ToListAsync(token);

    public Task<ApplicationUserPasskey?> FindAsync(byte[] credentialId, CancellationToken token) =>
        db.UserPasskeys.SingleOrDefaultAsync(row => row.CredentialId.SequenceEqual(credentialId), token);

    public Task<ApplicationUserPasskey?> FindAsync(Guid userId, Guid id, CancellationToken token) =>
        db.UserPasskeys.SingleOrDefaultAsync(row => row.UserId == userId && row.Id == id, token);

    public void Remove(IEnumerable<ApplicationUserPasskey> rows) => db.UserPasskeys.RemoveRange(rows);

    public static PasskeySummary Summary(ApplicationUserPasskey row) =>
        new(row.Id, row.Data.Name, row.CreatedAt, row.ConcurrencyStamp);

    public async Task<PasskeyChange> RecordAssertionAsync(Guid userId, UserPasskeyInfo assertion, CancellationToken token)
    {
        // Only update the existing credential. A concurrent revocation must never become an insert.
        var row = await FindAsync(assertion.CredentialId, token);
        if (row is null || row.UserId != userId || !row.Data.PublicKey.SequenceEqual(assertion.PublicKey))
            return PasskeyChange.Missing;

        if (row.Data.SignCount != 0 && assertion.SignCount <= row.Data.SignCount)
            return PasskeyChange.Conflict;

        row.Data.SignCount = assertion.SignCount;
        row.Data.IsBackedUp = assertion.IsBackedUp;
        row.Data.IsUserVerified = assertion.IsUserVerified;
        return new(ChangeStatus.Saved);
    }
}
