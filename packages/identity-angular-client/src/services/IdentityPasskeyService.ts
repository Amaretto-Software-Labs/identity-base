import { Inject, Injectable } from '@angular/core'
import type { IdentityAuthManager, PasskeySummary } from '@identity-base/client-core'
import { IDENTITY_AUTH_MANAGER } from '../tokens'
import { IdentityAuthService } from './IdentityAuthService'

@Injectable()
export class IdentityPasskeyService {
  constructor(
    @Inject(IDENTITY_AUTH_MANAGER) private readonly manager: IdentityAuthManager,
    private readonly auth: IdentityAuthService,
  ) {}

  configuration() { return this.manager.passkeys.configuration() }
  login() { return this.auth.loginWithPasskey() }
  list() { return this.manager.passkeys.list() }
  create(name: string) { return this.manager.passkeys.create(name) }
  rename(key: PasskeySummary, name: string) { return this.manager.passkeys.rename(key, name) }
  remove(key: PasskeySummary) { return this.manager.passkeys.remove(key) }
  cancel() { return this.manager.passkeys.cancel() }
}
