# Upgrade from 0.10 to 0.11

Identity.Base 0.11 requires .NET 10. Existing users can add passkeys after signing in with a password or a linked provider. The host checks account eligibility and preserves the existing second factor, OAuth consent and authorization code flow. Passkey signup and replacement by email are outside this release.

## Upgrading from 0.11.0

Upgrade every Identity.Base host to 0.11.1 to fix a passkey enrollment vulnerability in 0.11.0. Updating the client packages alone leaves the server unchanged. The patch uses the existing 0.11.0 schema.

Existing sessions still work for ordinary account access. Ask users to sign in again before changing passkeys. To add a key, use a password or linked provider and complete any required MFA. The ten-minute window starts when sign-in finishes. Refreshing a session keeps the original deadline.

## 1. Upgrade with passkeys off

1. Retarget the host and libraries to `net10.0`. Use a .NET 10 SDK, ASP.NET Core 10 runtime and EF Core 10 tools. Update all Identity.Base references together to `0.11.1`. Align the five npm packages when updating clients.
2. Check direct package pins throughout the project graph. The libraries reference EF Core 10.0.16 and OpenIddict 7.10.1. Older direct EF references can produce NU1605. The reference host uses Npgsql 10.0.4 or SQL Server 10.0.16. Rebuild any custom Identity store for the v3 schema.
3. Leave `Passkeys:Enabled` false. Deploy the additive schema before any instance accepts passkeys. The feature flag controls the endpoints and UI. Runtime and design time must use the same schema with either value.
4. Verify password and linked-provider sign-in, MFA, existing authorizations, logout and account access. Check the real callback URLs over HTTPS before enabling enrollment.

### Migration ownership

The reference host and organization sample apply their own migrations on startup. The NuGet packages ship the EF model. Hosts with their own snapshots need a new `AppDbContext` migration in their usual assembly. Keep the existing table prefix, provider, history table and custom model configuration. If the design-time factory supplies `IdentityOptions`, use `IdentitySchemaVersions.Version3` there too.

Generate and review the forward SQL in a development copy. Replace the project and previous migration with those of your host.

```sh
dotnet ef migrations add AddUserPasskeys --project My.Identity.Host --context Identity.Base.Data.AppDbContext --output-dir Migrations/App
dotnet ef migrations script PreviousMigration AddUserPasskeys --project My.Identity.Host --context Identity.Base.Data.AppDbContext
```

Expect one new `<prefix>_UserPasskeys` table, a user foreign key, a unique credential ID index and a user index. The application generates UUIDs. The reference PostgreSQL migrations also provision `uuid-ossp` and use `uuid_generate_v4()` for direct SQL inserts. Arrange for the extension to exist if the migration role cannot install it. Preserve this default when adapting the migration. Keep the credential data as owned JSON, along with UTC timestamps and a concurrency stamp.

Check the script for unexpected changes to existing users, logins, tokens, phone numbers and grants. Resolve any differences before applying it. The reference migrations refuse to downgrade credential storage. Keep customer-owned migrations forward-only too.

## 2. Configure one relying party

Choose the narrowest stable relying party ID valid for every browser origin where users will register and use these credentials. Use the domain of the page invoking WebAuthn or a suitable parent domain. Keep environments isolated. Changing the ID can strand existing passkeys. See [ASP.NET Core passkey configuration](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys/?view=aspnetcore-10.0).

For a frontend at `https://app.example.com` and an identity host at `https://id.example.com`, the application can use the following configuration.

```json
{
  "Cors": {
    "AllowedOrigins": ["https://app.example.com"]
  },
  "Passkeys": {
    "Enabled": true,
    "ServerDomain": "app.example.com",
    "AllowedOrigins": ["https://app.example.com"],
    "MaxPasskeysPerUser": 10,
    "AuthenticatorTimeoutSeconds": 180
  }
}
```

- List exact HTTPS origins including nondefault ports. Omit paths, trailing slashes and wildcards. Each entry must belong to the relying party and be allowed by CORS. Use the same site for the identity cookie and the browser page. Keep trusted proxy configuration consistent with the external HTTPS scheme.
- Register a public OpenIddict client with the authorization endpoint, authorization-code grant and exact callback URI. Keep consent enabled. Passkeys require discoverable credentials and user verification. Cross-origin frames cannot complete ceremonies.
- The default timeout is 180 seconds (30 to 300). The default limit is ten keys per user (1 to 50). The server binds a one-use challenge to an HTTP-only secure cookie, origin, operation and user or client. A second prompt in the same browser replaces the active handle.
- For multiple replicas, share persistent Data Protection keys and the application name. Route both requests to the same instance or register a shared `IPasskeyChallengeStore` in `Identity.Base.Features.Authentication.Passkeys`. Its `TakeAsync` must consume a nonexpired value atomically. The default cache is process-local and bounded to 8,192 entries. Restarting a replica can require a new prompt.
- Keep request bodies, cookies and authenticator responses out of logs. Monitor sign-in, MFA failures and callback errors using event names and correlation IDs.

### Local samples

Use `localhost` as the relying party ID. Set the origin on each host to its own sample app. Keep the existing HTTPS setup and Vite routes. You can point `SAMPLE_HTTPS_CERT` and `SAMPLE_HTTPS_KEY` at existing development PEM files. The browser test creates disposable PEM files in Linux and never installs a workstation trust certificate.

| App | Identity host | Browser origin | Client | Settings |
| --- | --- | --- | --- | --- |
| Identity sample | https://localhost:8181 | https://localhost:5174 | spa-client | Profile |
| Organization sample | https://localhost:8182 | https://localhost:5173 | org-sample-client | Dashboard |

For example, set `Passkeys__Enabled=true`, `Passkeys__ServerDomain=localhost` and `Passkeys__AllowedOrigins__0=https://localhost:5174` on the reference identity host. The organization host uses port 5173 for its allowed origin. The local sample hosts use separate applications and accounts. Use separate browser profiles if you work with both hosts at once because cookies are shared across ports on localhost.

## 3. Enroll and sign in

Use `auth.passkeys` from client-core, `usePasskeyLogin()` and `usePasskeys()` in React, or `IdentityPasskeyService` in Angular. Hide passkey actions when discovery fails or the browser lacks support. Keep the other sign-in methods available.

1. Sign in with a password or a currently linked provider. Within ten minutes, give the passkey a name and confirm the browser prompt. An account must retain an independent sign-in method. A passkey sign-in cannot authorize adding another passkey.
2. Sign out. Select **Sign in with a passkey** and verify on the authenticator. If the response contains `requiresTwoFactor: true`, finish the existing MFA flow using one of the returned methods. Only then start OAuth authorization and exchange the code with PKCE.
3. Check that the signed-in user can list, rename and remove their own passkeys. A credential change requires a recent session. On a conflict, reload the list before trying again. Removing a passkey from the account leaves any device-side copy under the user's control.

See the [HTTP contracts](../reference/http-api.md#passkeys) and the [shared sample controls](../../apps/shared/passkeys).

## 4. Revocation and rollback

Grant `users.reset-passkeys` only to the appropriate administrators. Custom catalogs must define the permission and assign it to the relevant role. The admin endpoint also requires admin authorization and durable auditing. A successful revocation removes the account’s enrolled keys and rotates the security stamp when at least one key existed.

Passkey management and pending passkey MFA check the security stamp on the next request. Other cookie sessions follow the host’s [security stamp validation interval](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.identity.securitystampvalidatoroptions.validationinterval?view=aspnetcore-10.0), which defaults to 30 minutes. Existing OAuth access and refresh tokens retain their own expiry and revocation rules. Use the host’s session and token revocation procedure if broader invalidation is required.

Before expanding a pilot, test a physical platform authenticator and a fallback sign-in. To pause the feature, set `Passkeys:Enabled` to false on all replicas, restart them, and verify password or provider access. Retain the schema and credentials. Re-enable with the original relying party ID. No database downgrade is needed.
