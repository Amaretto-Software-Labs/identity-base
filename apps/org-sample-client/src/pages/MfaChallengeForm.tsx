import { useState } from 'react'
import type { FormEvent } from 'react'
import { useAuthorization, useMfa } from '@identity-base/react-client'

export default function MfaChallengeForm({ methods }: { methods: string[] }) {
  const authorization = useAuthorization()
  const { sendChallenge, verifyChallenge, isLoading, error } = useMfa()
  const [method, setMethod] = useState(methods[0])
  const [code, setCode] = useState('')
  const [message, setMessage] = useState('')

  async function verify(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setMessage('')
    try {
      await verifyChallenge({ method, code })
    } catch {
      return // useMfa exposes verification errors to the form.
    }
    await authorization.startAuthorization()
  }

  async function sendCode() {
    setMessage('')
    try {
      await sendChallenge({ method })
      setMessage('Verification code sent.')
    } catch {
      // useMfa exposes delivery errors to the form.
    }
  }

  return (
    <form onSubmit={verify} className="mx-auto max-w-md space-y-4">
      <h1 className="text-2xl font-semibold">Verify your sign-in</h1>
      <label className="block">
        Verification method
        <select value={method} onChange={event => {
          setMethod(event.target.value)
          setCode('')
          setMessage('')
        }} disabled={isLoading || authorization.isLoading}>
          {methods.map(value => <option key={value} value={value}>{value}</option>)}
        </select>
      </label>
      {(method === 'sms' || method === 'email') &&
        <button type="button" onClick={sendCode} disabled={isLoading || authorization.isLoading}>Send verification code</button>}
      <label className="block">
        Verification code
        <input className="mt-1 block w-full rounded border p-2" autoComplete="one-time-code"
          required value={code} onChange={event => setCode(event.target.value)} />
      </label>
      {(error || authorization.error) && <p role="alert">{(error ?? authorization.error).message}</p>}
      {message && <p role="status">{message}</p>}
      <button className="rounded bg-slate-900 px-4 py-2 text-white" disabled={isLoading || authorization.isLoading}>Verify</button>
    </form>
  )
}
