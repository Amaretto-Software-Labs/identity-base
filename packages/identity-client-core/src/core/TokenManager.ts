import type { TokenStorage, TokenResponse, IdentityConfig } from './types'
import { ApiClient } from './ApiClient'
import { createTokenStorage, LocalStorageTokenStorage } from '../utils/storage'

export class TokenManager {
  private storage: TokenStorage
  private apiClient: ApiClient
  private config: IdentityConfig
  private refreshPromise: Promise<string> | null = null
  private logoutPromise: Promise<void> | null = null
  private sessionGeneration = 0
  private tokenRequests = new Set<Promise<TokenResponse>>()

  constructor(config: IdentityConfig) {
    this.config = config
    this.storage = createTokenStorage(config.tokenStorage)
    this.apiClient = new ApiClient(config)
  }

  getAccessToken(): string | null {
    return this.storage.getToken()
  }

  getRefreshToken(): string | null {
    return this.storage.getRefreshToken()
  }

  setTokens(tokenResponse: TokenResponse): void {
    if (this.logoutPromise) throw new Error('Logout is in progress.')
    if (!this.storeTokens(tokenResponse, this.sharedGeneration)) throw new Error('The session changed while storing tokens.')
  }

  get sharedGeneration(): string {
    return this.storage instanceof LocalStorageTokenStorage ? this.storage.getGeneration() : ''
  }

  private storeTokens(tokens: TokenResponse, sharedGeneration: string): boolean {
    if (this.storage instanceof LocalStorageTokenStorage) {
      return this.storage.writeTokens(sharedGeneration, tokens.access_token, tokens.refresh_token || undefined)
    }
    this.storage.setToken(tokens.access_token)
    if (tokens.refresh_token) this.storage.setRefreshToken(tokens.refresh_token)
    return true
  }

  async finishPendingRefresh(): Promise<void> {
    if (this.refreshPromise) {
      await this.refreshPromise.catch(() => {})
    }
  }

  /** Clear local credentials immediately and revoke any tokens issued by requests already in flight. */
  endSession(revoke: (accessTokens: Set<string>, refreshTokens: Set<string>) => Promise<void>): Promise<void> {
    if (!this.logoutPromise) {
      this.logoutPromise = this.drainSession(revoke).finally(() => { this.logoutPromise = null })
    }
    return this.logoutPromise
  }

  private async drainSession(revoke: (accessTokens: Set<string>, refreshTokens: Set<string>) => Promise<void>): Promise<void> {
    const access = this.getAccessToken()
    const refresh = this.getRefreshToken()
    const accessTokens = new Set(access ? [access] : [])
    const refreshTokens = new Set(refresh ? [refresh] : [])
    let invalidated = true
    try {
      this.clearSession((lastAccess, lastRefresh) => {
        if (lastAccess) accessTokens.add(lastAccess)
        if (lastRefresh) refreshTokens.add(lastRefresh)
      })
    } catch {
      invalidated = false
    }

    const responses = await Promise.allSettled(this.tokenRequests)
    for (const result of responses) {
      if (result.status === 'fulfilled') {
        accessTokens.add(result.value.access_token)
        if (result.value.refresh_token) refreshTokens.add(result.value.refresh_token)
      }
    }
    await revoke(accessTokens, refreshTokens)
    if (!invalidated) throw new Error('The browser could not confirm logout in shared storage.')
  }

  clearTokens(): void {
    this.clearSession()
  }

  private clearSession(collect?: (access: string | null, refresh: string | null) => void): void {
    this.sessionGeneration++
    if (this.storage instanceof LocalStorageTokenStorage) this.storage.clear(collect)
    else this.storage.clear()
    this.refreshPromise = null
  }

  async exchangeAuthorizationCode(code: string, codeVerifier: string, sharedGeneration = this.sharedGeneration): Promise<TokenResponse> {
    const form = new URLSearchParams({
      grant_type: 'authorization_code',
      code,
      code_verifier: codeVerifier,
      redirect_uri: this.config.redirectUri,
      client_id: this.config.clientId,
    })

    return this.requestTokens(form, sharedGeneration)
  }

  async refreshAccessToken(): Promise<string> {
    if (this.logoutPromise) throw new Error('Logout is in progress.')
    if (this.refreshPromise) return this.refreshPromise

    const sharedGeneration = this.sharedGeneration
    const refreshToken = this.getRefreshToken()
    if (!refreshToken) throw new Error('No refresh token available')

    const pending = this.performTokenRefresh(refreshToken, sharedGeneration)
    this.refreshPromise = pending
    try {
      return await pending
    } finally {
      if (this.refreshPromise === pending) this.refreshPromise = null
    }
  }

  private async performTokenRefresh(refreshToken: string, sharedGeneration: string): Promise<string> {
    const form = new URLSearchParams({
      grant_type: 'refresh_token',
      refresh_token: refreshToken,
      client_id: this.config.clientId,
    })

    const result = await this.requestTokens(form, sharedGeneration, refreshToken)
    return result.access_token
  }

  private async requestTokens(form: URLSearchParams, sharedGeneration: string, expectedRefreshToken?: string): Promise<TokenResponse> {
    if (this.logoutPromise) throw new Error('Logout is in progress.')
    const generation = this.sessionGeneration
    if (sharedGeneration !== this.sharedGeneration) throw new Error('The token request belongs to a previous session.')
    const request = this.apiClient.fetch<TokenResponse>('/connect/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: form.toString(),
    })
    this.tokenRequests.add(request)
    try {
      const tokens = await request
      if (generation !== this.sessionGeneration ||
          (expectedRefreshToken !== undefined && expectedRefreshToken !== this.getRefreshToken()) ||
          !this.storeTokens(tokens, sharedGeneration)) {
        // A logout on this manager already drains the response. Another tab
        // cannot see our request, so the receiving tab must revoke it.
        if (!this.logoutPromise) {
          const revocations = [this.revokeToken(tokens.access_token, 'access_token')]
          if (tokens.refresh_token) revocations.push(this.revokeToken(tokens.refresh_token, 'refresh_token'))
          const outcomes = await Promise.allSettled(revocations)
          if (outcomes.some(result => result.status === 'rejected')) {
            throw new Error('The server could not confirm token revocation for the previous session.')
          }
        }
        throw new Error('The token request belongs to a previous session.')
      }
      return tokens
    } finally {
      this.tokenRequests.delete(request)
    }
  }

  revokeToken(token: string, hint: 'access_token' | 'refresh_token'): Promise<void> {
    return this.apiClient.fetch<void>('/connect/revoke', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({ client_id: this.config.clientId, token, token_type_hint: hint }).toString(),
    })
  }

  private clearExpiredTokens(generation: string): void {
    if (this.storage instanceof LocalStorageTokenStorage) {
      // Automatic expiry cleanup may have raced a sign-in following logout.
      // Evict only the session whose token was inspected.
      if (generation !== this.sharedGeneration) return
      this.sessionGeneration++
      this.storage.removeTokens(generation)
      this.refreshPromise = null
    } else {
      this.clearTokens()
    }
  }

  async ensureValidToken(): Promise<string | null> {
    const sharedGeneration = this.sharedGeneration
    const accessToken = this.getAccessToken()
    if (!accessToken) {
      return null
    }

    const expiresAt = this.decodeTokenExpiry(accessToken)
    if (!expiresAt) {
      return accessToken
    }

    const now = Math.floor(Date.now() / 1000)
    const isExpired = expiresAt <= now
    const refreshThreshold = now + 30 // refresh 30s before expiry to avoid race conditions

    if (!(this.config.autoRefresh ?? true)) {
      if (isExpired) {
        this.clearExpiredTokens(sharedGeneration)
        return null
      }

      return accessToken
    }

    if (expiresAt > refreshThreshold) {
      return accessToken
    }

    const generation = this.sessionGeneration
    const refresh = this.getRefreshToken()
    try {
      return await this.refreshAccessToken()
    } catch (error) {
      if (generation === this.sessionGeneration && refresh === this.getRefreshToken()) {
        this.clearExpiredTokens(sharedGeneration)
      }
      throw error
    }
  }

  isAuthenticated(): boolean {
    return !!this.getAccessToken()
  }

  private decodeTokenExpiry(token: string): number | null {
    const parts = token.split('.')
    if (parts.length !== 3) {
      return null
    }

    try {
      const payload = JSON.parse(this.base64UrlDecode(parts[1])) as { exp?: unknown }
      return typeof payload.exp === 'number' ? payload.exp : null
    } catch {
      return null
    }
  }

  private base64UrlDecode(segment: string): string {
    const normalized = segment.replace(/-/g, '+').replace(/_/g, '/')
    const padded = normalized.padEnd(normalized.length + ((4 - (normalized.length % 4)) % 4), '=')

    if (typeof window === 'undefined') {
      const globalBuffer = typeof globalThis !== 'undefined' ? (globalThis as any).Buffer : undefined
      if (globalBuffer?.from) {
        return globalBuffer.from(padded, 'base64').toString('utf-8')
      }
    }

    return decodeURIComponent(
      Array.prototype.map
        .call(atob(padded), (c: string) => `%${`00${c.charCodeAt(0).toString(16)}`.slice(-2)}`)
        .join(''),
    )
  }
}
