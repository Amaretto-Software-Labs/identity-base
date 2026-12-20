# @identity-base/angular-client

Angular DI wrapper for Identity Base, built on `@identity-base/client-core`.

## Install

```bash
npm install @identity-base/angular-client
```

## Setup

```ts
import { provideIdentityClient } from '@identity-base/angular-client'

export const appConfig = {
  providers: [
    ...provideIdentityClient({
      apiBase: 'https://identity.example.com',
      clientId: 'spa-client',
      redirectUri: 'https://app.example.com/auth/callback',
      scope: 'openid profile email identity.api',
      tokenStorage: 'sessionStorage',
      autoRefresh: true,
      loginPath: '/login',
    }),
  ],
}
```

## Route Guard

```ts
import { IdentityRequireAuthGuard } from '@identity-base/angular-client'

export const routes: Routes = [
  {
    path: 'account',
    canActivate: [IdentityRequireAuthGuard],
    loadComponent: () => import('./account.component').then(m => m.AccountComponent),
  },
]
```

The package exports `IDENTITY_AUTH_MANAGER` for direct access to the full client-core surface, including `admin.servicePrincipals`.

## Passkeys

`provideIdentityClient` registers `IdentityPasskeyService`. Inject it, check `(await passkeys.configuration()).enabled` and call `passkeys.login()` from a button click. Keep password sign-in available when discovery fails or the browser prompt closes. The service shares the loading state and sign-in events of `IdentityAuthService`. When the response requires a second factor, finish the MFA flow before requesting authorization.

For settings, call `list()`, `create(name)`, `rename(entry, name)` and `remove(entry)` on the same service. Refresh entries after each change. Use HTTPS with an application cookie on the same site as the identity host.
