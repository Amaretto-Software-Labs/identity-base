using Identity.Base.Data;
using Identity.Base.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OrgSampleApi.Hosting.Infrastructure;

namespace OrgSampleApi.Hosting.Infrastructure.DesignTime;

internal sealed class OrgSampleAppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string TablePrefix = "OrgSample";

    public AppDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddEntityFrameworkNpgsql();
        services.AddSingleton<IOptions<IdentityDbNamingOptions>>(Microsoft.Extensions.Options.Options.Create(new IdentityDbNamingOptions
        {
            TablePrefix = TablePrefix
        }));
        var provider = services.BuildServiceProvider();

        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseInternalServiceProvider(provider)
            .UseApplicationServiceProvider(provider)
            .UseOrgSampleProvider(configuration, typeof(Program).Assembly.FullName);

        return new AppDbContext(builder.Options);
    }
}
