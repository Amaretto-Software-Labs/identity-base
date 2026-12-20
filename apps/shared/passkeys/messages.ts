export const text = {
  signIn: 'Sign in with a passkey',
  waiting: 'Waiting for your device…',
  heading: 'Passkeys',
  description: 'Sign in with your fingerprint, face, screen lock, or security key. Keep your password or linked account for recovery.',
  name: 'Passkey name',
  example: 'For example, Work laptop',
  add: 'Add passkey',
  empty: 'You haven’t added a passkey yet.',
  loading: 'Loading passkeys…',
  limit: 'Remove a passkey before adding another.',
  fallbackName: 'Unnamed passkey',
  rename: 'Rename',
  remove: 'Remove',
  save: 'Save',
  cancel: 'Cancel',
  reload: 'Refresh passkeys',
  confirm: (name: string) => 'Remove “' + name + '” from this account?',
  created: 'Passkey added.',
  removed: 'Passkey removed from this account.',
  renamed: 'Passkey renamed.',
  cancelled: 'The passkey prompt closed. You can try again or use another sign-in method.',
  reauthenticate: 'Sign out and sign in again with your password or linked account to manage passkeys.',
  stale: 'Your passkeys changed. Refresh the list and try again.',
  failed: 'Couldn’t complete the passkey request. Try again or use another sign-in method.',
  duplicate: 'This device already has a passkey for this account.',
  revoke: 'Revoke all passkeys',
  revokeFailed: 'Couldn’t revoke passkeys. Check the account and try again.',
  passwordHelp: 'Sign in with the email and password for your account.',
  signInHelp: 'Use your password or a passkey. If your account uses two-factor authentication, you’ll verify the second factor next.',
  confirmRevoke: (email: string) => 'Revoke all passkeys for ' + email + '? They’ll need their password or a linked account to sign in.',
  revoked: (count: number) => count === 1 ? 'Revoked one passkey.' : 'Revoked ' + count + ' passkeys.',
}

export function passkeyProblem(error: unknown) {
  if (error instanceof DOMException) {
    if (error.name === 'NotAllowedError' || error.name === 'AbortError') return text.cancelled
    if (error.name === 'InvalidStateError') return text.duplicate
  }
  const status = (error as { status?: number } | null)?.status
  if (status === 401 || status === 403) return text.reauthenticate
  if (status === 409 || status === 404) return text.stale
  return text.failed
}
