# @identity-base/client-core

Framework-agnostic TypeScript client core for Identity Base. It supports PKCE, token refresh, same-origin cookie fallback, registration/recovery/MFA/profile flows, external providers, permissions, and typed admin APIs for users, roles, permissions, and service principals.

## Install

```bash
npm install @identity-base/client-core
```

## Usage

```ts
import { IdentityAuthManager } from '@identity-base/client-core'

const auth = new IdentityAuthManager({
  apiBase: 'https://identity.example.com',
  clientId: 'spa-client',
  redirectUri: 'https://app.example.com/auth/callback',
  scope: 'openid profile email identity.api',
  tokenStorage: 'sessionStorage',
  autoRefresh: true,
})

await auth.startAuthorization()

// Administrative APIs use explicit namespaces.
const principals = await auth.admin.servicePrincipals.list({ page: 1, pageSize: 25 })
```

`tokenStorage` defaults to `sessionStorage` and `autoRefresh` defaults to `true`. Requests include credentials, attach bearer tokens when available, accept Problem Details or plain-text errors, and handle empty `204` responses.

Full documentation: [docs/packages/identity-base-client-core/index.md](../../docs/packages/identity-base-client-core/index.md).

## Passkeys

Use HTTPS and a same-site Identity.Base host with passkeys enabled. Show the sign-in action when `(await auth.passkeys.configuration()).enabled` is true. Keep password or provider sign-in available if discovery fails or the user dismisses the browser prompt.

Call this function from a button click. A pending second factor uses the same verification flow as password sign-in.

```ts
async function signInWithPasskey() {
  const result = await auth.passkeys.login()
  if (result.requiresTwoFactor) return result.methods
  await auth.startAuthorization()
}
```

A recent password or provider session can add a passkey with `auth.passkeys.create('Work laptop')`. Show the results of `auth.passkeys.list()`, pass a current entry to `rename(entry, name)` or `remove(entry)`, and reload the list after each change. These calls use the application cookie. An administrator with `users.reset-passkeys` can call `auth.admin.users.revokePasskeys(userId)` with the admin access token.
