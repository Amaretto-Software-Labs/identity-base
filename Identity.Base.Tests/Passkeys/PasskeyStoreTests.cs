using Microsoft.EntityFrameworkCore.Diagnostics;
using Identity.Base.Data;
using Identity.Base.Identity;
using Identity.Base.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Identity.Base.Tests.Passkeys;

public sealed class PasskeyStoreTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task UpgradeAddsOnlyCredentialStorage(string provider)
    {
        await using var services = PasskeyDatabase.Services(provider);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrations = db.Database.GetMigrations().ToArray();
        var index = Array.FindIndex(migrations, name => name.EndsWith("_AddUserPasskeys", StringComparison.Ordinal));
        index.ShouldBeGreaterThan(0);
        var migrator = db.GetService<IMigrator>();
        var script = migrator.GenerateScript(migrations[index - 1], migrations[index]);
        script.ShouldContain("Host_UserPasskeys");
        script.ShouldContain("IX_Host_UserPasskeys_CredentialId");
        script.ShouldNotContain("ALTER TABLE");
        script.ShouldNotContain("DROP ");
        script.ShouldNotContain("DELETE FROM");
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [DatabaseFact("PostgreSql")]
    public Task UpgradePostgres() => UpgradePreservesUsersAndSupportsIdentityStore("PostgreSql");

    [DatabaseFact("SqlServer")]
    public Task UpgradeSqlServer() => UpgradePreservesUsersAndSupportsIdentityStore("SqlServer");

    private static async Task UpgradePreservesUsersAndSupportsIdentityStore(string provider)
    {
        await using var services = PasskeyDatabase.Services(provider);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var previous = db.Database.GetMigrations().TakeWhile(name =>
            !name.EndsWith("_AddUserPasskeys", StringComparison.Ordinal)).Last();
        (await db.Database.GetAppliedMigrationsAsync()).ShouldBeEmpty();
        await db.GetService<IMigrator>().MigrateAsync(previous);
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = "pilot", Email = "pilot@example.com" };
        (await users.CreateAsync(user, "PilotPassword123!")).Succeeded.ShouldBeTrue();
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var restored = (await users.FindByIdAsync(user.Id.ToString()))!;
        (await users.CheckPasswordAsync(restored, "PilotPassword123!")).ShouldBeTrue();
        await VerifyCredentialAsync(users, db, restored);
    }

    private static async Task VerifyCredentialAsync(UserManager<ApplicationUser> users, AppDbContext db, ApplicationUser user)
    {
        var credential = PasskeyDatabase.TestCredential();
        (await users.AddOrUpdatePasskeyAsync(user, credential)).Succeeded.ShouldBeTrue();
        db.ChangeTracker.Clear();
        var row = await db.UserPasskeys.AsNoTracking().SingleAsync();
        row.Id.ShouldNotBe(Guid.Empty);
        row.CreatedAt.ShouldNotBe(default);
        row.UpdatedAt.ShouldBe(row.CreatedAt);
        user = (await users.FindByIdAsync(user.Id.ToString()))!;
        var stored = (await users.GetPasskeysAsync(user)).Single();
        stored.Name.ShouldBe("Laptop");
        stored.Name = "Office";
        (await users.AddOrUpdatePasskeyAsync(user, stored)).Succeeded.ShouldBeTrue();
        db.ChangeTracker.Clear();
        var updated = await db.UserPasskeys.AsNoTracking().SingleAsync();
        updated.ConcurrencyStamp.ShouldNotBe(row.ConcurrencyStamp);
        updated.Data.Name.ShouldBe("Office");
        updated.CreatedAt.ShouldBe(row.CreatedAt);
    }
}

internal sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute(string provider)
    {
        if (!PasskeyDatabase.Enabled(provider)) Skip = $"Set IDENTITY_TEST_{provider} to run with an isolated server.";
    }
}

internal static class PasskeyDatabase
{
    internal static UserPasskeyInfo TestCredential() =>
        new(Guid.NewGuid().ToByteArray(), [1, 2, 3], DateTimeOffset.UtcNow, 0,
            ["internal"], true, false, false, [1], [2]) { Name = "Laptop" };

    internal static bool Enabled(string provider) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"IDENTITY_TEST_{provider}"));

    internal static string Connection(string provider)
    {
        var server = Environment.GetEnvironmentVariable($"IDENTITY_TEST_{provider}") ??
            (provider == "PostgreSql" ? "Host=localhost" : "Server=localhost");
        return $"{server};Database=IdentityTest_{Guid.NewGuid():N}";
    }

    internal static void ConfigureIsolatedHost(DbContextOptionsBuilder builder)
    {
        // The entire suite creates many differently configured hosts. EF checks its global
        // cache size even for uncached providers. Keep logging that diagnostic in these fixtures.
        builder.EnableServiceProviderCaching(false)
            .ConfigureWarnings(warnings => warnings.Log(CoreEventId.ManyServiceProvidersCreatedWarning));
    }

    internal static ServiceProvider Services(string provider)
    {
        var services = new ServiceCollection().AddLogging();
        services.Configure<IdentityDbNamingOptions>(options => options.TablePrefix = "Host");
        services.AddIdentityCore<ApplicationUser>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
            .AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        var connection = Connection(provider);
        var assembly = $"Identity.Base.Host.{provider}Migrations";
        services.AddDbContext<AppDbContext>(builder =>
        {
            ConfigureIsolatedHost(builder);
            if (provider == "PostgreSql")
                builder.UseNpgsql(connection, sql => sql.MigrationsAssembly(assembly).EnableRetryOnFailure());
            else
                builder.UseSqlServer(connection, sql => sql.MigrationsAssembly(assembly).EnableRetryOnFailure());
        });
        return services.BuildServiceProvider();
    }
}
