# Admin Operations Guide

This guide walks operators through enabling and using the Identity Base admin surface. It covers API configuration, required roles and permissions, and the day-to-day workflows available in the sample React console (`apps/sample-client`).

> Repository: [Identity Base on GitHub](https://github.com/Amaretto-Software-Labs/identity-base)  
> Documentation index: [`docs/`](https://github.com/Amaretto-Software-Labs/identity-base/tree/main/docs)  
> Issues & support: [GitHub Issues](https://github.com/Amaretto-Software-Labs/identity-base/issues)

## 1. Prerequisites
- Identity Base host running (e.g., `dotnet run --project Identity.Base.Host`).
- Database schema up to date. Generate migrations from your host project (Identity + Roles + any add-ons) and apply them via `dotnet ef database update` or your startup helper before exposing the admin APIs. Service principals require migrations for both `ServicePrincipalDbContext` and `IdentityRolesDbContext`.
- At least one admin user seeded with the appropriate roles/permissions (`users.read`, `users.manage-roles`, `roles.read`, `roles.manage`, `users.create`, etc.). You can configure these in `Roles:Definitions` and `Roles:DefaultAdminRoles` inside `appsettings`.
- OAuth client with the `identity.admin` scope. The sample SPA requests this scope by default.

## 2. Configuration Checklist
1. **Roles & Permissions**
   - Define admin-facing permissions under `Permissions:Definitions` in configuration.
   - Grant the reserved `identity.admin` permission to global roles that use the admin API. Assign each role the endpoint permissions it needs. In the reference host, `SupportAgent` can request the admin scope and still has only its four user-management permissions.
   - Set `Roles:DefaultAdminRoles` to assign the admin role automatically when you seed or create an administrator.
   - Tune diagnostic logging thresholds via `Identity:Admin:Diagnostics:SlowQueryThreshold` (defaults to `00:00:00.500`).

2. **Seeding Admin Accounts**
   - Use `IdentitySeed` options to create a bootstrap admin account on startup, or register an account manually and assign roles via `/admin/users/{id}/roles` once you have an initial admin.

3. **Scopes & Clients**
   - Configure the admin OAuth client in `OpenIddict:Applications` with the `identity.admin` scope.
   - Update `apps/sample-client/.env` (or rely on defaults) to request that scope: `VITE_AUTHORIZE_SCOPE="openid profile email offline_access identity.api identity.admin"`.

## 3. Starting the Admin Console
1. Run the host: `dotnet run --project Identity.Base.Host` (listens on `https://localhost:5000` by default).
2. Launch the sample client: `cd apps/sample-client && npm install && npm run dev` (hosts at `http://localhost:5174` by default; override with `PORT`).
3. Sign in with an administrator account. Once authenticated, the navigation bar exposes an **Admin** link.
4. The admin route is protected by a permission guard that calls `/users/me/permissions`. The link and pages load only if the current user holds at least `users.read` and `roles.read`.

## 4. Key Workflows
### 4.1 User Management (`/admin/users`)
- **List & Search:** `GET /admin/users` accepts `page`, `pageSize` (max 100), `search`, `role`, `locked`, `deleted`, and `sort` (`createdAt[:asc|:desc]`, `email[:asc|:desc]`). Combine these to page through large directories without downloading every user.
- **Create Users:** optional display name, role assignments, confirmation/password reset emails.
- **Mutations:** lock/unlock, soft delete/restore, force password reset, reset MFA, resend confirmation email.
- **Detail View:** update profile flags, phone attributes, metadata; inspect external logins; manage role assignments inline.
- **Audit Trail:** admin actions emit audit events (e.g., `AdminUserLocked`, `AdminUserRolesUpdated`). Check your configured audit sink for details.

### 4.2 Role Management (`/admin/roles`)
- **CRUD:** create, edit, or delete roles (system roles cannot be deleted or renamed).
- **List Options:** `GET /admin/roles` supports the same `page`/`pageSize` pattern plus `search`, `isSystemRole`, and `sort` (`name[:desc]`, `userCount[:asc|:desc]`).
- **Permissions:** select from the catalog defined in configuration. The admin UI can paste an existing permission ID that is not visible in the current page, but it does not create new catalog entries. For new permission IDs, prefer lowercase letters, digits, periods, hyphens, or underscores, and avoid spaces. `GET /admin/permissions` mirrors the paging API (`page`, `pageSize`, `search`, `sort=name|roleCount`) for large catalogs.
- Role editors need a current `roles.manage` grant and each permission they add or remove. Renaming or deleting a role requires authority over its full permission set. Editing a configured default admin role also requires the editor to hold that role. The API reserves configured default admin names for their original roles.
- **Usage Count:** each role entry shows how many users are assigned, preventing accidental removal of in-use roles.

### 4.3 Service Principals (`/admin/service-principals`)

Enable the optional `Identity.Base.ServicePrincipals` package, map `MapIdentityBaseServicePrincipalEndpoints()`, and migrate both `ServicePrincipalDbContext` and the updated `IdentityRolesDbContext`. The [package guide](../packages/identity-base-service-principals/index.md) contains complete wiring and migration commands.

Grant only the permissions each operator needs:

| Permission | Capability |
| --- | --- |
| `service-principals.read` | List principals, inspect details/roles, and list credential metadata. |
| `service-principals.create` | Create a principal and receive its generated immutable client ID. |
| `service-principals.update` | Change display names using optimistic concurrency. |
| `service-principals.disable` | Disable or restore a principal. |
| `service-principals.manage-roles` | Add or remove global roles whose permissions the operator holds. Changing a configured default admin role also requires the operator to hold that role. |
| `service-principals.manage-credentials` | Issue credentials for principals whose assigned roles the operator can delegate. Revoke a credential or all credentials for a principal. |

Recommended provisioning and rotation workflow:

1. Create the principal with a descriptive workload name.
2. Assign an existing least-privilege role; role names must already exist in the shared RBAC store.
3. Issue one named credential per deployment or workload and set an expiry.
4. Copy the returned plaintext secret directly to an approved secret store. It is returned once and cannot be recovered.
5. Verify a `client_credentials` exchange and inspect `sub`, `client_id`, `identity.principal_type`, and `identity.permissions`.
6. For rotation, issue the replacement first, deploy it, verify it, then revoke the old credential.

Client IDs are immutable. Role changes appear in newly issued access tokens, not tokens already in circulation. Revoking one credential blocks future exchanges with that secret but does not invalidate existing tokens. Use revoke-all or disable when existing token entries must also be revoked.

Disabling a principal revokes all credentials and OpenIddict token entries. Restoring it does not restore credentials; issue a new credential explicitly. A product-specific `IServicePrincipalLifecycleListener` may also reject disable with `409 Conflict` until required cleanup has completed.

## 5. API Reference Snapshot
- `GET /admin/users` — list users (requires `users.read`).
- `GET /admin/users/{id}` — fetch user detail (`users.read`).
- `POST /admin/users` — create user (`users.create`).
- `PUT /admin/users/{id}` — update profile flags/metadata (`users.update`).
- `POST /admin/users/{id}/lock` / `unlock` — mutate lockout state (`users.lock`).
- `POST /admin/users/{id}/force-password-reset` — send reset email (`users.reset-password`).
- `POST /admin/users/{id}/passkeys/revoke` requires `users.reset-passkeys` and an enabled host. Check the returned revocation count and the durable audit record. See [session invalidation](upgrade-0.11.md#4-revocation-and-rollback).
- `POST /admin/users/{id}/mfa/reset` — clear MFA enrollment (`users.reset-mfa`).
- `PUT /admin/users/{id}/roles` replaces global role assignments. The caller needs `users.manage-roles` and every permission in each role they add or remove. Keep other assigned roles in the submitted list to preserve them. Adding or removing a configured default admin role also requires the caller to hold that role. Hosts with a custom `IRoleAssignmentService` must implement `TryAssignRolesAsync` and apply only the immutable role IDs its callback approves. Registration uses `AddRolesAsync` to append configured defaults while preserving existing grants.
- `DELETE /admin/users/{id}` — soft delete (`users.delete`).
- `POST /admin/users/{id}/restore` — restore (`users.delete`).
- `GET /admin/roles` — list roles (`roles.read`).
- `POST /admin/roles` — create role (`roles.manage`).
- `PUT /admin/roles/{id}` — update role (`roles.manage`).
- `DELETE /admin/roles/{id}` — delete role (`roles.manage`).
- `GET /admin/permissions` — list permission catalog (`roles.read`).
- `GET /users/me/permissions` — resolves effective permissions for the signed-in user (returns an array of strings).
- `GET /admin/service-principals` — paged list with `page`, `pageSize`, `search`, and `disabled` filters (`service-principals.read`).
- `GET /admin/service-principals/{id}` — detail plus current role names (`service-principals.read`).
- `POST /admin/service-principals` — create from a display name (`service-principals.create`).
- `PUT /admin/service-principals/{id}` — update display name and concurrency stamp (`service-principals.update`).
- `POST /admin/service-principals/{id}/disable` / `restore` — change lifecycle state (`service-principals.disable`).
- `GET /admin/service-principals/{id}/roles` / `PUT /admin/service-principals/{id}/roles` — inspect or replace role assignments (`service-principals.read` / `service-principals.manage-roles`).
- `GET /admin/service-principals/{id}/credentials` / `POST /admin/service-principals/{id}/credentials` — list metadata or issue a secret (`service-principals.read` / `service-principals.manage-credentials`).
- `POST /admin/service-principals/{id}/credentials/{credentialId}/revoke` — revoke one secret (`service-principals.manage-credentials`).
- `POST /admin/service-principals/{id}/credentials/revoke-all` — revoke all secrets and token entries (`service-principals.manage-credentials`).

### 5.1 Client SDK Example

The framework-agnostic client, and the React package that re-exports it, expose the same workflow:

```ts
const servicePrincipals = authManager.admin.servicePrincipals

const principal = await servicePrincipals.create({ displayName: 'Invoice Worker' })
await servicePrincipals.updateRoles(principal.id, ['InvoiceWorker'])

const credential = await servicePrincipals.issueCredential(principal.id, {
  name: 'production',
  expiresAt: '2027-01-01T00:00:00Z',
})

// Persist credential.secret now. No later API can return it.
```

## 6. Troubleshooting
- **404 on `/users/me/permissions`:** ensure `app.MapIdentityRolesUserEndpoints()` is called (already wired in `Identity.Base.Host/Program.cs`).
- **Admin link missing:** verify the signed-in user has `roles.read` and `users.read`. Also confirm `/users/me/permissions` is returning data (watch the network tab or use curl).
- **403 responses:** double-check that the access token or cookie contains both the admin scope and the required permission claims.
- **Migrations failing:** inspect the logs for failures in your migration runner (CLI or startup helper). Fix connection strings/permissions, rerun `dotnet ef database update`, then restart the host so seeding can continue.
- **Service principal gets `unauthorized_client`:** verify it is enabled and requests only scopes granted through `Identity:ServicePrincipals:AllowedScopes` when the principal was created.
- **Service principal gets `invalid_client`:** the secret is incorrect, expired, revoked, or belongs to a disabled principal.
- **Machine token has stale permissions:** role changes do not mutate existing token claims; request a new access token.

## 7. Next Steps
- Customize the React admin pages by copying `apps/sample-client/src/pages/admin` into your own SPA and replacing the styling or UX components.
- Extend the permission catalog with domain-specific actions. Ensure configuration and UI selectors stay in sync.
- Integrate audit events with your observability stack so each privileged action is tracked end-to-end.

For broader setup guidance (mail, OAuth clients, Docker compose), refer to `docs/guides/getting-started.md` and `docs/guides/integration-guide.md`.

## Resources
- [Identity Base repository](https://github.com/Amaretto-Software-Labs/identity-base)
- [Documentation folder](https://github.com/Amaretto-Software-Labs/identity-base/tree/main/docs)
- [Issue tracker](https://github.com/Amaretto-Software-Labs/identity-base/issues)
- [AGENTS guide](../../AGENTS.md) — contributor playbook and non-negotiable rules
