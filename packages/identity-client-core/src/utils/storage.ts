import type { TokenStorage } from '../core/types'

export class LocalStorageTokenStorage implements TokenStorage {
  private readonly generationKey = 'identity:session_generation'

  getGeneration(): string {
    return typeof localStorage === 'undefined' ? '' : localStorage.getItem(this.generationKey) ?? ''
  }

  private key(kind: 'access' | 'refresh', generation: string): string {
    // The initial generation reads credentials saved by earlier SDK versions.
    return `identity:${kind}_token${generation ? ':' + generation : ''}`
  }

  private read(kind: 'access' | 'refresh'): string | null {
    try {
      const generation = this.getGeneration()
      const token = localStorage.getItem(this.key(kind, generation))
      return generation === this.getGeneration() ? token : null
    } catch {
      return null
    }
  }

  getToken(): string | null {
    return this.read('access')
  }

  getRefreshToken(): string | null {
    return this.read('refresh')
  }

  setToken(token: string): void {
    this.writeTokens(this.getGeneration(), token)
  }

  setRefreshToken(token: string): void {
    this.writeTokens(this.getGeneration(), undefined, token)
  }

  writeTokens(generation: string, access?: string, refresh?: string): boolean {
    if (typeof localStorage === 'undefined') return false
    try {
      if (this.getGeneration() !== generation) return false
      // Logout can run in another tab between any two storage operations. Write
      // only to the captured generation, even if a new session has already begun.
      if (access !== undefined) localStorage.setItem(this.key('access', generation), access)
      if (refresh !== undefined) localStorage.setItem(this.key('refresh', generation), refresh)
      if (this.getGeneration() === generation) return true
    } catch {
      // A partial write must not leave the newly issued credentials in use.
    }
    this.removeTokens(generation)
    return false
  }

  removeTokens(generation: string): void {
    localStorage.removeItem(this.key('access', generation))
    localStorage.removeItem(this.key('refresh', generation))
  }

  clear(collect?: (access: string | null, refresh: string | null) => void): void {
    if (typeof localStorage === 'undefined') return
    const generation = this.getGeneration()
    // getRandomValues is available on HTTP origins as well as HTTPS.
    const next = Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('')
    try {
      localStorage.setItem(this.generationKey, next)
    } finally {
      // Include grants another tab published just before the generation changed.
      // Evict the outgoing credentials even if the storage quota rejected the marker.
      collect?.(localStorage.getItem(this.key('access', generation)), localStorage.getItem(this.key('refresh', generation)))
      this.removeTokens(generation)
    }
  }
}

export class SessionStorageTokenStorage implements TokenStorage {
  private tokenKey = 'identity:access_token'
  private refreshTokenKey = 'identity:refresh_token'

  getToken(): string | null {
    try {
      return sessionStorage.getItem(this.tokenKey)
    } catch {
      return null
    }
  }

  setToken(token: string): void {
    try {
      sessionStorage.setItem(this.tokenKey, token)
    } catch {
      // Silently fail if sessionStorage is not available
    }
  }

  getRefreshToken(): string | null {
    try {
      return sessionStorage.getItem(this.refreshTokenKey)
    } catch {
      return null
    }
  }

  setRefreshToken(token: string): void {
    try {
      sessionStorage.setItem(this.refreshTokenKey, token)
    } catch {
      // Silently fail if sessionStorage is not available
    }
  }

  clear(): void {
    try {
      sessionStorage.removeItem(this.tokenKey)
      sessionStorage.removeItem(this.refreshTokenKey)
    } catch {
      // Silently fail if sessionStorage is not available
    }
  }
}

export class MemoryTokenStorage implements TokenStorage {
  private token: string | null = null
  private refreshToken: string | null = null

  getToken(): string | null {
    return this.token
  }

  setToken(token: string): void {
    this.token = token
  }

  getRefreshToken(): string | null {
    return this.refreshToken
  }

  setRefreshToken(token: string): void {
    this.refreshToken = token
  }

  clear(): void {
    this.token = null
    this.refreshToken = null
  }
}

export function createTokenStorage(type: 'localStorage' | 'sessionStorage' | 'memory' = 'sessionStorage'): TokenStorage {
  switch (type) {
    case 'localStorage':
      return new LocalStorageTokenStorage()
    case 'sessionStorage':
      return new SessionStorageTokenStorage()
    case 'memory':
      return new MemoryTokenStorage()
    default:
      return new LocalStorageTokenStorage()
  }
}
