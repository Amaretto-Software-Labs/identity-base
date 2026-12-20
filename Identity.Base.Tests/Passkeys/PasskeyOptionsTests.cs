using Identity.Base.Data;
using Identity.Base.Identity;
using Identity.Base.Options;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Identity.Base.Tests.Passkeys;

public class PasskeyOptionsTests : IClassFixture<IdentityApiFactory>
{
    private readonly IdentityApiFactory _factory;

    public PasskeyOptionsTests(IdentityApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("example.com", "https://app.example.com", true)]
    [InlineData("localhost", "https://localhost:5174", true)]
    [InlineData("example.com", "https://other.example.com", false)]
    [InlineData("example.com", "https://app.example.com/login", false)]
    [InlineData("example.com", "https://notexample.com", false)]
    [InlineData("example.com", "https://user@app.example.com", false)]
    [InlineData("example.com", "http://app.example.com", false)]
    [InlineData("*.example.com", "https://app.example.com", false)]
    [InlineData("", "https://app.example.com", false)]
    public void ChecksOriginAgainstDomainAndCors(string domain, string origin, bool valid)
    {
        var cors = new CorsSettings
        {
            AllowedOrigins = ["https://app.example.com", "https://localhost:5174",
                "https://notexample.com", "http://app.example.com", "https://user@app.example.com"]
        };
        var validator = new PasskeyOptionsValidator(Microsoft.Extensions.Options.Options.Create(cors));
        var settings = new PasskeyOptions { Enabled = true, ServerDomain = domain, AllowedOrigins = [origin] };
        validator.Validate(null, settings).Succeeded.ShouldBe(valid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoreModelIsIndependentOfFeatureAvailability(bool enabled)
    {
        using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<CorsSettings>(config => config.AllowedOrigins = ["https://localhost:5174"]);
            services.PostConfigure<PasskeyOptions>(config =>
            {
                config.Enabled = enabled;
                config.ServerDomain = "localhost";
                config.AllowedOrigins = ["https://localhost:5174"];
            });
        }));
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider;
        provider.GetRequiredService<IOptions<IdentityOptions>>().Value.Stores.SchemaVersion.ShouldBe(IdentitySchemaVersions.Version3);
        if (enabled)
        {
            var identity = provider.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value;
            identity.UserVerificationRequirement.ShouldBe("required");
            identity.ResidentKeyRequirement.ShouldBe("required");
            identity.ServerDomain.ShouldBe("localhost");
        }

        var entity = provider.GetRequiredService<AppDbContext>().Model.FindEntityType(typeof(ApplicationUserPasskey))!;
        entity.FindPrimaryKey()!.Properties.Single().ValueGenerated.ShouldBe(ValueGenerated.Never);
        entity.FindProperty(nameof(ApplicationUserPasskey.CredentialId))!.IsNullable.ShouldBeFalse();
        entity.GetIndexes().ShouldContain(index => index.IsUnique && index.Properties.Single().Name == "CredentialId");
        entity.FindProperty(nameof(ApplicationUserPasskey.ConcurrencyStamp))!.IsConcurrencyToken.ShouldBeTrue();
    }
}
