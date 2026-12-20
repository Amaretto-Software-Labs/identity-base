import { PasskeyButton } from '../../../shared/passkeys/PasskeyButton'
import { text as passkeyText } from '../../../shared/passkeys/messages'
import { useState } from 'react'
import type { FormEvent } from 'react'
import { useLogin, usePasskeyLogin, type LoginResponse, type PasskeyLoginResponse, useAuthorization } from '@identity-base/react-client'
import MfaChallengeForm from './MfaChallengeForm'

export default function LoginPage() {
  const [methods, setMethods] = useState<string[] | null>(null)
  const authorization = useAuthorization()
  const onSuccess = async (response: LoginResponse | PasskeyLoginResponse) => {
    if (response.requiresTwoFactor) {
      setPassword('')
      setMethods(response.methods?.length ? response.methods : ['authenticator', 'recovery'])
    } else {
      await authorization.startAuthorization()
    }
  }
  const passkey = usePasskeyLogin()
  const { login, isLoading, error } = useLogin({ onSuccess })
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    await login({ email, password })
  }

  if (methods) return <MfaChallengeForm methods={methods} />

  return (
    <div className="mx-auto max-w-md space-y-6">
      <header className="space-y-2">
        <h1 className="text-2xl font-semibold text-slate-900">Sign in</h1>
        <p className="text-sm text-slate-600">
          {passkey.enabled ? passkeyText.signInHelp : passkeyText.passwordHelp}
        </p>
      </header>

      <form onSubmit={handleSubmit} className="space-y-4">
        <div>
          <label htmlFor="login-email" className="block text-sm font-medium text-slate-700">
            Email
          </label>
          <input
            id="login-email"
            type="email"
            required
            autoComplete="email"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 shadow-sm focus:border-slate-500 focus:outline-none focus:ring-2 focus:ring-slate-200"
            disabled={passkey.isLoading || isLoading || authorization.isLoading}
          />
        </div>

        <div>
          <label htmlFor="login-password" className="block text-sm font-medium text-slate-700">
            Password
          </label>
          <input
            id="login-password"
            type="password"
            required
            autoComplete="current-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 shadow-sm focus:border-slate-500 focus:outline-none focus:ring-2 focus:ring-slate-200"
            disabled={passkey.isLoading || isLoading || authorization.isLoading}
          />
        </div>

        {(error || authorization.error) && <p role="alert" className="text-sm text-red-600">{(error ?? authorization.error).message}</p>}

        <button
          type="submit"
          disabled={passkey.isLoading || isLoading || authorization.isLoading}
          className="w-full rounded-md bg-slate-900 px-4 py-2 text-sm font-semibold text-white shadow-sm hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-70"
        >
          {isLoading ? 'Signing in…' : 'Sign in'}
        </button>
      </form>

      <PasskeyButton passkey={passkey} disabled={isLoading || authorization.isLoading} onSuccess={onSuccess} />
    </div>
  )
}
