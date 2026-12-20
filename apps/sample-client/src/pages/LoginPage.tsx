import { PasskeyButton } from '../../../shared/passkeys/PasskeyButton'
import { text as passkeyText } from '../../../shared/passkeys/messages'
import { useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate, Link } from 'react-router-dom'
import { useLogin, usePasskeyLogin, type LoginResponse, type PasskeyLoginResponse, useIdentityContext } from '@identity-base/react-client'
import { CONFIG } from '../config'

export default function LoginPage() {
  const navigate = useNavigate()
  const { authManager } = useIdentityContext()
  const onSuccess = (response: LoginResponse | PasskeyLoginResponse) => {
    if (response.requiresTwoFactor) {
      navigate('/mfa', { state: { methods: response.methods ?? [] }, replace: true })
    } else {
      navigate('/', { replace: true })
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

  const renderExternalSection = () => {
    const providers = CONFIG.externalProviders

    if (providers.length === 0) {
      return (
        <p className="text-center text-sm text-slate-500">
          No external providers are configured.
        </p>
      )
    }

    return (
      <div className="space-y-3">
        <div className="text-center">
          <span className="bg-slate-50 px-2 text-sm text-slate-500">or continue with</span>
        </div>
        <div className="flex flex-col gap-2">
          {providers.map((provider) => (
            <button
              key={provider}
              disabled={isLoading || passkey.isLoading}
              type="button"
              onClick={() => {
                const url = authManager.buildExternalStartUrl(provider, 'login', window.location.origin)
                window.location.href = url
              }}
              className="flex items-center justify-center gap-2 rounded-md border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
            >
              {formatProviderLabel(provider)}
            </button>
          ))}
        </div>
      </div>
    )
  }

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
          <label htmlFor="email" className="block text-sm font-medium text-slate-700">
            Email
          </label>
          <input
            id="email"
            type="email"
            required
            autoComplete="email"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            disabled={passkey.isLoading || isLoading}
            className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 shadow-sm focus:border-slate-500 focus:outline-none focus:ring-2 focus:ring-slate-200"
          />
        </div>

        <div>
          <label htmlFor="password" className="block text-sm font-medium text-slate-700">
            Password
          </label>
          <input
            id="password"
            type="password"
            required
            autoComplete="current-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            disabled={passkey.isLoading || isLoading}
            className="mt-1 w-full rounded-md border border-slate-300 px-3 py-2 shadow-sm focus:border-slate-500 focus:outline-none focus:ring-2 focus:ring-slate-200"
          />
        </div>

        {error && <p className="text-sm text-red-600">{error.message}</p>}

        <button
          type="submit"
          disabled={passkey.isLoading || isLoading}
          className="w-full rounded-md bg-slate-900 px-4 py-2 text-sm font-semibold text-white shadow-sm hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-70"
        >
          {isLoading ? 'Signing in…' : 'Sign in'}
        </button>
      </form>

      <PasskeyButton passkey={passkey} disabled={isLoading} onSuccess={onSuccess} />

      {renderExternalSection()}

      <div className="text-center text-sm">
        <Link to="/forgot-password" className="text-slate-600 hover:text-slate-900">
          Forgot your password?
        </Link>
      </div>
    </div>
  )
}

function formatProviderLabel(provider: string): string {
  return provider
    .split(/[-_\s]+/)
    .filter(Boolean)
    .map(segment => segment.charAt(0).toUpperCase() + segment.slice(1))
    .join(' ')
}
