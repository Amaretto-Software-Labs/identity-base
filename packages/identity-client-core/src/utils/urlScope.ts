export function matchesUrlScope(url: string, scope: string, base = globalThis.location?.href): boolean {
  if (!scope) return false
  try {
    const target = new URL(url, base)
    const allowed = new URL(scope, base)
    if (!['https:', 'http:'].includes(allowed.protocol) || target.origin !== allowed.origin) {
      return false
    }
    const path = allowed.pathname.replace(/\/$/, '')
    return target.pathname === path || target.pathname.startsWith(path + '/')
  } catch {
    return false
  }
}
