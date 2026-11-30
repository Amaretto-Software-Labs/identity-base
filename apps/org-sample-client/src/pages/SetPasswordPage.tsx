import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { apiFetch } from '../api/client'

export default function SetPasswordPage() {
  const [params] = useSearchParams()
  const [password, setPassword] = useState('')
  const [message, setMessage] = useState('')
  const [complete, setComplete] = useState(false)

  async function submit(event: FormEvent) {
    event.preventDefault()
    try {
      await apiFetch('/auth/reset-password', {
        method: 'POST',
        body: JSON.stringify({ userId: params.get('userId'), token: params.get('token'), password }),
      })
      setPassword('')
      setComplete(true)
      setMessage('Password saved. Sign in and open your invitation to join the organization.')
    } catch {
      setMessage('Unable to set your password. Check the link and the password requirements.')
    }
  }

  return <main className="mx-auto max-w-lg space-y-4 p-6">
    <h1>Set your password</h1>
    {!complete && <form onSubmit={submit} className="space-y-3">
      <label htmlFor="new-password">New password</label>
      <input id="new-password" type="password" autoComplete="new-password" required minLength={12}
        value={password} onChange={event => setPassword(event.target.value)} />
      <button type="submit">Save password</button>
    </form>}
    <p role="status">{message}</p>
  </main>
}
