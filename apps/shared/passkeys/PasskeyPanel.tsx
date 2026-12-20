import { useEffect, useRef, useState } from 'react'
import { usePasskeys, type PasskeySummary } from '@identity-base/react-client'
import { text, passkeyProblem } from './messages'

const secondary = 'rounded-md border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-100 disabled:opacity-60'
const primary = 'rounded-md bg-slate-900 px-4 py-2 text-sm font-semibold text-white hover:bg-slate-800 disabled:opacity-60'
const field = 'min-w-0 flex-1 rounded-md border border-slate-300 px-3 py-2 text-sm'

export function PasskeyPanel() {
  const { client, enabled, maxPasskeysPerUser } = usePasskeys()
  const [keys, setKeys] = useState<PasskeySummary[]>()
  const [name, setName] = useState('')
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState('')
  const [notice, setNotice] = useState('')
  const heading = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    if (!enabled) return
    let current = true
    setKeys(undefined)
    setProblem('')
    client.list().then(
      result => { if (current) setKeys(result) },
      reason => { if (current) setProblem(passkeyProblem(reason)) },
    )
    return () => { current = false }
  }, [client, enabled])

  if (!enabled) return null

  async function update(change?: () => Promise<unknown>, message = '') {
    setBusy(true)
    setProblem('')
    setNotice('')
    try {
      if (change) {
        await change()
        setNotice(message)
        setKeys(undefined)
      }
      setKeys(await client.list())
      heading.current?.focus()
    } catch (reason) {
      setProblem(passkeyProblem(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section aria-labelledby="passkeys-title" className="space-y-4 rounded-lg border border-slate-200 bg-white p-5 text-sm shadow-sm">
      <div className="space-y-1">
        <h2 id="passkeys-title" ref={heading} tabIndex={-1} className="font-semibold text-slate-900">{text.heading}</h2>
        <p className="text-slate-600">{text.description}</p>
      </div>
      {keys && <fieldset disabled={busy} className="space-y-4">
        {keys.length === 0 && <p className="text-slate-600">{text.empty}</p>}
        <ul className="divide-y divide-slate-200">
          {keys.map(key => <PasskeyRow key={key.id + key.concurrencyStamp} item={key}
            rename={next => update(() => client.rename(key, next), text.renamed)}
            remove={() => update(() => client.remove(key), text.removed)} />)}
        </ul>
        {keys.length >= maxPasskeysPerUser ? <p>{text.limit}</p> : (
          <form className="space-y-2" onSubmit={event => {
            event.preventDefault()
            void update(async () => {
              await client.create(name.trim())
              setName('')
            }, text.created)
          }}>
            <label htmlFor="passkey-name" className="block font-medium text-slate-700">{text.name}</label>
            <div className="flex flex-col gap-2 sm:flex-row">
              <input id="passkey-name" type="text" required maxLength={100} value={name} autoComplete="off"
                onChange={event => setName(event.target.value)} placeholder={text.example} className={field} />
              <button type="submit" className={primary} disabled={!name.trim()}>{text.add}</button>
            </div>
          </form>
        )}
      </fieldset>}
      <p role="status" className="text-slate-700">{busy || (!keys && !problem) ? text.loading : notice}</p>
      {problem && <div className="space-y-2">
        <p role="alert" className="text-red-700">{problem}</p>
        <button type="button" className={secondary} disabled={busy} onClick={() => update()}>{text.reload}</button>
      </div>}
    </section>
  )
}

interface RowProps {
  item: PasskeySummary
  rename: (name: string) => Promise<void>
  remove: () => Promise<void>
}

function PasskeyRow({ item, rename, remove }: RowProps) {
  const label = item.name || text.fallbackName
  const [editing, setEditing] = useState(false)
  const [name, setName] = useState(label)
  const edit = useRef<HTMLButtonElement>(null)
  const cancel = () => {
    setEditing(false)
    setName(label)
    requestAnimationFrame(() => edit.current?.focus())
  }
  return (
    <li className="py-2">
      {editing ? (
        <form className="flex flex-wrap gap-2" onSubmit={event => { event.preventDefault(); void rename(name.trim()) }}>
          <input type="text" value={name} autoFocus onChange={event => setName(event.target.value)}
            onKeyDown={event => { if (event.key === 'Escape') cancel() }} autoComplete="off"
            aria-label={text.name} className={field} maxLength={100} required />
          <button type="submit" className={primary} disabled={!name.trim() || name.trim() === label}>{text.save}</button>
          <button type="button" className={secondary} onClick={cancel}>{text.cancel}</button>
        </form>
      ) : (
        <div className="flex flex-wrap items-center gap-2">
          <div className="min-w-0 flex-1 basis-36">
            <p className="break-words font-medium text-slate-900">{label}</p>
            <time className="text-xs text-slate-500" dateTime={item.createdAt}>{new Date(item.createdAt).toLocaleDateString()}</time>
          </div>
          <button type="button" className={secondary} ref={edit} onClick={() => setEditing(true)}>{text.rename}</button>
          <button type="button" className={secondary} onClick={() => { if (window.confirm(text.confirm(label))) void remove() }}>
            {text.remove}
          </button>
        </div>
      )}
    </li>
  )
}
