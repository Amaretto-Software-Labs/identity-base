using System.ComponentModel.DataAnnotations;

namespace Identity.Base.Options;

public sealed class PasskeyOptions
{
    public const string SectionName = "Passkeys";

    public bool Enabled { get; set; }
    public string ServerDomain { get; set; } = string.Empty;
    public List<string> AllowedOrigins { get; set; } = [];

    [Range(1, 50)]
    public int MaxPasskeysPerUser { get; set; } = 10;

    [Range(30, 300)]
    public int AuthenticatorTimeoutSeconds { get; set; } = 180;
}
