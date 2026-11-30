using Identity.Base.Roles.Entities;
using Microsoft.EntityFrameworkCore;

namespace Identity.Base.Roles;

public partial class IdentityRolesDbContext
{
    // EF InMemory has neither foreign-key constraints nor transactions. Coordinate
    // role/assignment commits across context instances, including direct EF writers.
    private static readonly SemaphoreSlim InMemoryRoleWrites = new(1, 1);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (!NeedsInMemoryRoleCheck()) return base.SaveChanges(acceptAllChangesOnSuccess);

        InMemoryRoleWrites.Wait();
        try
        {
            ValidateInMemoryRoleWrites();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        finally
        {
            InMemoryRoleWrites.Release();
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (!NeedsInMemoryRoleCheck()) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        await InMemoryRoleWrites.WaitAsync(cancellationToken);
        try
        {
            ValidateInMemoryRoleWrites();
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        finally
        {
            InMemoryRoleWrites.Release();
        }
    }

    private bool NeedsInMemoryRoleCheck() =>
        Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory" &&
        ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
            && entry.Entity is Role or RolePermission or UserRole or ServicePrincipalRole);

    private void ValidateInMemoryRoleWrites()
    {
        var roleEntries = ChangeTracker.Entries<Role>().ToArray();
        var changed = roleEntries.Where(entry => entry.State is EntityState.Deleted or EntityState.Modified)
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Property(role => role.ConcurrencyStamp).OriginalValue);
        if (changed.Count > 0)
        {
            var ids = changed.Keys.ToArray();
            var stored = Roles.AsNoTracking().Where(role => ids.Contains(role.Id))
                .Select(role => new { role.Id, role.ConcurrencyStamp }).ToArray();
            if (stored.Length != changed.Count || stored.Any(role => role.ConcurrencyStamp != changed[role.Id]))
            {
                throw new DbUpdateConcurrencyException("Role was modified by another process.");
            }
        }

        var deleted = roleEntries.Where(entry => entry.State == EntityState.Deleted).Select(entry => entry.Entity.Id).ToArray();
        if (deleted.Length > 0 && (UserRoles.Any(grant => deleted.Contains(grant.RoleId))
            || ServicePrincipalRoles.Any(grant => deleted.Contains(grant.RoleId))))
        {
            throw new DbUpdateConcurrencyException("Role is assigned and cannot be deleted.");
        }

        var granted = ChangeTracker.Entries<UserRole>().Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity.RoleId)
            .Concat(ChangeTracker.Entries<ServicePrincipalRole>().Where(entry => entry.State == EntityState.Added)
                .Select(entry => entry.Entity.RoleId))
            .Concat(ChangeTracker.Entries<RolePermission>().Where(entry => entry.State == EntityState.Added)
                .Select(entry => entry.Entity.RoleId))
            .ToHashSet();
        granted.ExceptWith(roleEntries.Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.Id));
        if (granted.Count > 0 && (granted.Overlaps(deleted) || Roles.Count(role => granted.Contains(role.Id)) != granted.Count))
        {
            throw new DbUpdateConcurrencyException("A requested role no longer exists.");
        }
        if (deleted.Length > 0)
        {
            // InMemory only cascades relationships tracked by this context.
            RolePermissions.RemoveRange(RolePermissions.Where(grant => deleted.Contains(grant.RoleId)));
        }

    }
}
