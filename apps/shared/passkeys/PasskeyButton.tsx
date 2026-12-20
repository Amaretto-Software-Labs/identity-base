import { useRef } from 'react'
import type { PasskeyLoginResponse, usePasskeyLogin } from '@identity-base/react-client'
import { text, passkeyProblem } from './messages'

interface Props {
  passkey: ReturnType<typeof usePasskeyLogin>
  disabled: boolean
  onSuccess: (response: PasskeyLoginResponse) => void | Promise<void>
}

export function PasskeyButton({ passkey, disabled, onSuccess }: Props) {
  const button = useRef<HTMLButtonElement>(null)
  if (!passkey.enabled) return null

  async function signIn() {
    try {
      await onSuccess(await passkey.login())
    } catch {
      requestAnimationFrame(() => button.current?.focus())
    }
  }

  return (
    <div className="space-y-2">
      <button type="button" ref={button} onClick={signIn} disabled={disabled || passkey.isLoading}
        className="flex w-full items-center justify-center gap-2 rounded-md border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-800 shadow-sm hover:bg-slate-100 disabled:opacity-70">
        <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" className="h-5 w-5">
          <circle cx="8" cy="8" r="3.5" />
          <path d="M2 20v-1a6 6 0 0 1 11-3" strokeLinecap="round" />
          <circle cx="18" cy="11" r="3.5" />
          <path d="M18 14.5V22m0-4h3m-3 3h2" strokeLinecap="round" />
        </svg>
        {passkey.isLoading ? text.waiting : text.signIn}
      </button>
      {passkey.error != null && <p role="alert" className="text-sm text-red-700">{passkeyProblem(passkey.error)}</p>}
    </div>
  )
}
