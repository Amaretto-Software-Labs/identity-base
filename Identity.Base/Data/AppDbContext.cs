using Identity.Base.Identity;
using Identity.Base.OpenIddict;
using Identity.Base.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.Base.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, ApplicationRole, Guid,
        IdentityUserClaim<Guid>, IdentityUserRole<Guid>, IdentityUserLogin<Guid>,
        IdentityRoleClaim<Guid>, IdentityUserToken<Guid>, ApplicationUserPasskey>(options)
{
    public DbSet<OpenIddictApplication> OpenIddictApplications => Set<OpenIddictApplication>();
    public DbSet<OpenIddictAuthorization> OpenIddictAuthorizations => Set<OpenIddictAuthorization>();
    public DbSet<OpenIddictScope> OpenIddictScopes => Set<OpenIddictScope>();
    public DbSet<OpenIddictToken> OpenIddictTokens => Set<OpenIddictToken>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        ConfigureTableNaming(modelBuilder);
        ConfigurePasskeys(modelBuilder);

        var customizationOptions = this.GetService<IDbContextOptions>()
                ?.FindExtension<IdentityBaseModelCustomizationOptionsExtension>()
                ?.Options
            ?? ((IInfrastructure<IServiceProvider>)this).Instance?.GetService<IdentityBaseModelCustomizationOptions>();
        if (customizationOptions is not null)
        {
            foreach (var configure in customizationOptions.AppDbContextCustomizations)
            {
                configure(modelBuilder);
            }
        }
    }

    private void ConfigureTableNaming(ModelBuilder modelBuilder)
    {
        var prefix = IdentityDbNamingHelper.ResolveTablePrefix(this);

        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.ToTable(IdentityDbNamingHelper.Table(prefix, "Users"));
            entity.HasIndex(user => user.Email)
                .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "Users_Email"));
            entity.HasIndex(user => user.NormalizedEmail)
                .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "Users_NormalizedEmail"))
                .IsUnique();
            entity.HasIndex(user => user.NormalizedUserName)
                .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "Users_NormalizedUserName"))
                .IsUnique();
            entity.HasIndex(user => user.CreatedAt)
                .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "Users_CreatedAt"));
        });

        modelBuilder.Entity<ApplicationRole>(entity =>
        {
            entity.ToTable(IdentityDbNamingHelper.Table(prefix, "Roles"));
            entity.HasIndex(role => role.NormalizedName)
                .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "Roles_NormalizedName"))
                .IsUnique();
        });

        modelBuilder.Entity<IdentityUserClaim<Guid>>().ToTable(IdentityDbNamingHelper.Table(prefix, "UserClaims"));
        modelBuilder.Entity<IdentityUserLogin<Guid>>().ToTable(IdentityDbNamingHelper.Table(prefix, "UserLogins"));
        modelBuilder.Entity<IdentityUserToken<Guid>>().ToTable(IdentityDbNamingHelper.Table(prefix, "UserTokens"));
        modelBuilder.Entity<IdentityRoleClaim<Guid>>().ToTable(IdentityDbNamingHelper.Table(prefix, "RoleClaims"));
        modelBuilder.Entity<IdentityUserRole<Guid>>().ToTable(IdentityDbNamingHelper.Table(prefix, "UserRoles"));

        modelBuilder.Entity<OpenIddictApplication>().ToTable(IdentityDbNamingHelper.Table(prefix, "OpenIddictApplications"));
        modelBuilder.Entity<OpenIddictAuthorization>().ToTable(IdentityDbNamingHelper.Table(prefix, "OpenIddictAuthorizations"));
        modelBuilder.Entity<OpenIddictScope>().ToTable(IdentityDbNamingHelper.Table(prefix, "OpenIddictScopes"));
        modelBuilder.Entity<OpenIddictToken>().ToTable(IdentityDbNamingHelper.Table(prefix, "OpenIddictTokens"));
    }

    private void ConfigurePasskeys(ModelBuilder builder)
    {
        // Identity v3 sets shorter defaults for existing keys. Preserve the 0.10 column widths.
        builder.Entity<ApplicationUser>().Property(user => user.PhoneNumber).Metadata.SetMaxLength(null);
        var login = builder.Entity<IdentityUserLogin<Guid>>();
        login.Property(row => row.LoginProvider).Metadata.SetMaxLength(null);
        login.Property(row => row.ProviderKey).Metadata.SetMaxLength(null);
        var token = builder.Entity<IdentityUserToken<Guid>>();
        token.Property(row => row.LoginProvider).Metadata.SetMaxLength(null);
        token.Property(row => row.Name).Metadata.SetMaxLength(null);

        var prefix = IdentityDbNamingHelper.ResolveTablePrefix(this);
        var passkey = builder.Entity<ApplicationUserPasskey>();
        passkey.ToTable(IdentityDbNamingHelper.Table(prefix, "UserPasskeys"));
        passkey.HasKey(row => row.Id);
        passkey.Property(row => row.Id).ValueGeneratedNever();
        passkey.Property(row => row.CredentialId).HasMaxLength(1024).IsRequired();
        passkey.HasIndex(row => row.CredentialId).IsUnique()
            .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "UserPasskeys_CredentialId"));
        passkey.HasIndex(row => row.UserId)
            .HasDatabaseName(IdentityDbNamingHelper.Index(prefix, "UserPasskeys_UserId"));
        passkey.Property(row => row.ConcurrencyStamp).HasMaxLength(32).IsRequired().IsConcurrencyToken();
        // Keep the model identical for standalone design-time factories without Identity DI.
        passkey.HasOne<ApplicationUser>().WithMany().HasForeignKey(row => row.UserId).IsRequired();
        passkey.OwnsOne(row => row.Data).ToJson();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampPasskeyChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampPasskeyChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampPasskeyChanges()
    {
        foreach (var entry in ChangeTracker.Entries<ApplicationUserPasskey>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = entry.Entity.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else if (entry.State == EntityState.Modified ||
                entry.State == EntityState.Unchanged && entry.Reference(row => row.Data).TargetEntry?.State == EntityState.Modified)
            {
                entry.Property(row => row.UpdatedAt).CurrentValue = DateTimeOffset.UtcNow;
                entry.Property(row => row.ConcurrencyStamp).CurrentValue = Guid.NewGuid().ToString("N");
            }
        }
    }
}
