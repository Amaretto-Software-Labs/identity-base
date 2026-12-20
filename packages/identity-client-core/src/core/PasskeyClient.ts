import type { ApiClient } from './ApiClient'
import type { PasskeyConfiguration, PasskeyLoginResponse, PasskeySummary } from './types'
import { IdentityError } from '../utils/errors'
import {
  isPasskeySupported,
  parsePasskeyCreationOptions,
  parsePasskeyRequestOptions,
  serializePasskeyCredential,
} from '../utils/passkeys'

const keys = '/users/me/passkeys'
const authentication = '/auth/passkeys/authentication'
const browserHeaders = { 'X-Identity-Passkey': '1' }

export class PasskeyClient {
  private active?: AbortController
  private submitting?: Promise<PasskeyLoginResponse>

  constructor(
    private readonly api: ApiClient,
    private readonly clientId: string,
    private readonly signedIn: (signal: AbortSignal) => Promise<void>,
  ) {}

  async configuration(): Promise<PasskeyConfiguration> {
    const off = { enabled: false, maxPasskeysPerUser: 0 }
    if (!isPasskeySupported()) return off
    try {
      const result = await this.api.fetch<PasskeyConfiguration>('/auth/passkeys/configuration')
      return result?.enabled === true ? result : off
    } catch (error) {
      if (error instanceof IdentityError && error.status === 404) return off
      throw error
    }
  }

  login(): Promise<PasskeyLoginResponse> {
    return this.prompt(async signal => {
      const clientId = this.clientId
      const json = await this.api.fetch<string>(authentication + '/options', {
        method: 'POST', headers: browserHeaders, body: JSON.stringify({ clientId }), parse: 'text',
      })
      signal.throwIfAborted()
      const result = await navigator.credentials.get({ publicKey: parsePasskeyRequestOptions(json), signal })
      const credential = this.serialize(result, signal)
      this.submitting = this.api.fetch<PasskeyLoginResponse>(authentication, {
        method: 'POST', headers: browserHeaders, body: JSON.stringify({ clientId, credential }),
      })
      try {
        const response = await this.submitting
        signal.throwIfAborted()
        if (!response.requiresTwoFactor) await this.signedIn(signal)
        signal.throwIfAborted()
        return response
      } finally {
        this.submitting = undefined
      }
    })
  }

  list(): Promise<PasskeySummary[]> {
    return this.api.fetch(keys)
  }

  create(name: string): Promise<PasskeySummary> {
    return this.prompt(async signal => {
      const json = await this.api.fetch<string>(keys + '/creation/options', {
        method: 'POST', headers: browserHeaders, parse: 'text',
      })
      signal.throwIfAborted()
      const result = await navigator.credentials.create({ publicKey: parsePasskeyCreationOptions(json), signal })
      const credential = this.serialize(result, signal)
      return this.api.fetch<PasskeySummary>(keys, {
        method: 'POST', headers: browserHeaders, body: JSON.stringify({ name, credential }),
      })
    })
  }

  rename(key: PasskeySummary, name: string): Promise<void> {
    return this.api.fetch(keys + '/' + encodeURIComponent(key.id), {
      method: 'PUT', headers: browserHeaders, body: JSON.stringify({ name, concurrencyStamp: key.concurrencyStamp }),
    })
  }

  remove(key: PasskeySummary): Promise<void> {
    return this.api.fetch(keys + '/' + encodeURIComponent(key.id), {
      method: 'DELETE', headers: { ...browserHeaders, 'If-Match': '"' + key.concurrencyStamp + '"' },
    })
  }

  // Settle a submitted assertion before logout clears the application cookie.
  async cancel(): Promise<void> {
    this.active?.abort()
    await this.submitting?.catch(() => undefined)
  }

  private async prompt<T>(run: (signal: AbortSignal) => Promise<T>): Promise<T> {
    if (!isPasskeySupported()) throw new IdentityError('Passkeys are unavailable in this browser.')
    if (this.active) throw new IdentityError('A passkey prompt is already open.')
    this.active = new AbortController()
    try {
      return await run(this.active.signal)
    } finally {
      this.active = undefined
    }
  }

  private serialize(result: Credential | null, signal: AbortSignal) {
    signal.throwIfAborted()
    if (!result || result.type !== 'public-key') throw new DOMException('No passkey selected.', 'NotAllowedError')
    return serializePasskeyCredential(result as PublicKeyCredential)
  }
}
