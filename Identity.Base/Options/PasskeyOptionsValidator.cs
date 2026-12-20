using Microsoft.Extensions.Options;

namespace Identity.Base.Options;

internal sealed class PasskeyOptionsValidator(IOptions<CorsSettings> cors) : IValidateOptions<PasskeyOptions>
{
    public ValidateOptionsResult Validate(string? name, PasskeyOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var domain = options.ServerDomain;
        if (string.IsNullOrWhiteSpace(domain) || Uri.CheckHostName(domain) != UriHostNameType.Dns
            || domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains('*')
            || (!domain.Contains('.') && !domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return ValidateOptionsResult.Fail("Passkeys:ServerDomain must be a DNS domain or localhost.");
        }

        if (options.AllowedOrigins is not { Count: > 0 })
        {
            return ValidateOptionsResult.Fail("Passkeys:AllowedOrigins must contain at least one HTTPS origin.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in options.AllowedOrigins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
                || uri.UserInfo.Length != 0
                || !(uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
                     || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                || !seen.Add(origin)
                || !cors.Value.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                return ValidateOptionsResult.Fail(
                    "Each passkey origin must be a distinct HTTPS origin under ServerDomain and listed in Cors:AllowedOrigins.");
            }
        }

        return ValidateOptionsResult.Success;
    }
}
