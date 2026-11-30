# Identity.Base.Roles

> Full documentation lives at [docs/packages/identity-base-roles/index.md](../docs/packages/identity-base-roles/index.md). This README highlights the basics for quick reference.

Role-based access control primitives for Identity Base. Includes:

- EF Core entities and configuration for roles, permissions, role-permission associations, user-role links, service-principal-role links, and audit entries.
- Configuration binding for role/permission definitions and default role assignments.
- Services for role assignment and permission resolution.
- `ClaimsPrincipal` helpers for parsing and checking `identity.permissions` claims.
- Optional DbContext (`IdentityRolesDbContext`) with convenience registration helpers.

## Usage

```csharp
// Register RBAC services and configure the provided DbContext
var rolesBuilder = services.AddIdentityRoles(
    configuration,
    configureDbContext: (sp, options) =>
    {
        var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Primary")
            ?? throw new InvalidOperationException("ConnectionStrings:Primary must be set.");

        options.UseNpgsql(connectionString); // or UseSqlServer(connectionString)
    });

// Or map an existing DbContext that implements IRoleDbContext
rolesBuilder.UseDbContext<AppDbContext>();

// Map endpoints when building the app
app.MapIdentityRolesUserEndpoints();

// During startup
await app.Services.SeedIdentityRolesAsync(); // host-controlled migrations must run first
```

Consumers opt in explicitly; no additional tables are created unless the package is referenced and configured.

`ServicePrincipalRole` is deliberately parallel to `UserRole`: it shares the same
role and permission catalog without changing user assignment APIs. Hosts upgrading
to 0.9.x must generate a migration for the new `ServicePrincipalRoles` set.

### Privileged OAuth scopes

Hosts can map interactive OAuth scopes to required global user permissions under `Roles:RequiredGlobalPermissionByScope`. For example, mapping `identity.admin` to the permission `identity.admin` requires a current global role assignment at authorization, code exchange, and refresh. Organization role assignments cannot satisfy this check.
