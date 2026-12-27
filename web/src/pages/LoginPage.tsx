import { useState, type FormEvent } from 'react'
import { Navigate, useLocation, useNavigate } from 'react-router'
import { QRCodeSVG } from 'qrcode.react'
import { mfaSetup, useAuth } from '../lib/session'
const demoEmail = import.meta.env.VITE_DEMO_EMAIL as string | undefined
const demoPassword = import.meta.env.VITE_DEMO_PASSWORD as string | undefined

type Step =
  | { kind: 'password' }
  | { kind: 'setup'; mfaToken: string; sharedKey: string; uri: string }
  | { kind: 'verify'; mfaToken: string }
  | { kind: 'codes'; codes: string[] }

const input = 'mt-1 w-full rounded-lg border border-line bg-surface px-3 py-2'
const button = 'w-full rounded-lg bg-brand px-3 py-2 font-medium text-on-brand hover:bg-brand-hover disabled:opacity-60'

export default function LoginPage() {
  const { user, login, verifyMfa } = useAuth()
  const navigate = useNavigate()
  // Day 30: the consent page sends people here and wants them back. Only our own pages can set this.
  const next = (useLocation().state as { next?: string } | null)?.next ?? '/'
  const [step, setStep] = useState<Step>({ kind: 'password' })
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  if (user && step.kind === 'password') return <Navigate to={next} replace />

  async function run(action: () => Promise<void>) {
    setBusy(true)
    setError('')
    try { await action() } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  function submitPassword(e: FormEvent) {
    e.preventDefault()
    void run(async () => {
      const r = await login(email, password)
      if (r.done) { navigate(next, { replace: true }); return }
      if (r.setupRequired) {
        const s = await mfaSetup(r.mfaToken)
        setStep({ kind: 'setup', mfaToken: r.mfaToken, sharedKey: s.sharedKey, uri: s.authenticatorUri })
      } else {
        setStep({ kind: 'verify', mfaToken: r.mfaToken })
      }
    })
  }

  function submitCode(e: FormEvent) {
    e.preventDefault()
    if (step.kind !== 'setup' && step.kind !== 'verify') return
    const token = step.mfaToken
    void run(async () => {
      const codes = await verifyMfa(token, code)
      if (codes.length > 0) setStep({ kind: 'codes', codes })
      else navigate(next, { replace: true })
    })
  }

  const errorLine = error && <p role="alert" className="text-sm text-bad">{error}</p>

  return (
    <main className="grid min-h-dvh place-items-center p-4">
      <div className="w-full max-w-sm space-y-4 rounded-card border border-line bg-surface p-6 shadow-sm">
        <div>
          <h1 className="text-xl font-semibold">GrowthDesk</h1>
          <p className="text-sm text-muted">Harbourline, Northpaw, Falcon · demo with fake data only</p>
        </div>
        {step.kind === 'password' && (
          <>
            <form onSubmit={submitPassword} className="space-y-4">
              <label className="block text-sm">Email
                <input type="email" required autoComplete="username" value={email} onChange={e => setEmail(e.target.value)} className={input} />
              </label>
              <label className="block text-sm">Password
                <input type="password" required autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} className={input} />
              </label>
              {errorLine}
              <button disabled={busy} className={button}>{busy ? 'Signing in…' : 'Sign in'}</button>
            </form>

            {demoEmail && demoPassword && (
              <button type="button" disabled={busy}
                onClick={() => void run(async () => {
                  const r = await login(demoEmail, demoPassword)
                  if (r.done) navigate(next, { replace: true })
                })}
                className="w-full rounded-lg border border-line px-3 py-2 text-sm hover:bg-sunken">
                Try the demo (read-only)
              </button>
            )}
          </>
        )}

        {(step.kind === 'setup' || step.kind === 'verify') && (
          <form onSubmit={submitCode} className="space-y-4">
            {step.kind === 'setup' ? (
              <div className="space-y-3 text-sm">
                <p>Your role needs two-step sign-in. Scan this with an authenticator app such as Microsoft Authenticator or Google Authenticator.</p>
                <div className="flex justify-center">
                  <div className="rounded-lg bg-white p-3"><QRCodeSVG value={step.uri} size={168} /></div>
                </div>
                <p className="text-muted">Can't scan? Enter this key: <code className="break-all font-mono">{step.sharedKey}</code></p>
              </div>
            ) : (
              <p className="text-sm">Enter the 6-digit code from your authenticator app, or one of your recovery codes.</p>
            )}
            <label className="block text-sm">Code
              <input required autoFocus autoComplete="one-time-code" inputMode={step.kind === 'setup' ? 'numeric' : 'text'}
                value={code} onChange={e => setCode(e.target.value)} className={input} />
            </label>
            {errorLine}
            <button disabled={busy} className={button}>{busy ? 'Checking…' : 'Verify'}</button>
          </form>
        )}

        {step.kind === 'codes' && (
          <div className="space-y-3 text-sm">
            <p>Two-step sign-in is on. Save these recovery codes somewhere safe. Each one works once if you lose your phone.</p>
            <ul className="grid grid-cols-2 gap-2 font-mono">
              {step.codes.map(c => <li key={c} className="rounded bg-sunken px-2 py-1">{c}</li>)}
            </ul>
            <button onClick={() => navigate(next, { replace: true })} className={button}>I've saved them</button>
          </div>
        )}
      </div>
    </main>
  )
}