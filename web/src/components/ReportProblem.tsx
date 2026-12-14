import { useState } from 'react'
import html2canvas from 'html2canvas-pro'
import { api, getLastCorrelationId } from '../lib/api'
import { Button, fieldClass } from './ui'

// Takes a picture of the page. Anything inside [data-private] is replaced by a grey box first,
// in a copy of the page, so the real screen never changes and personal details never leave the browser.
async function capture(): Promise<Blob> {
  const canvas = await html2canvas(document.body, {
    scale: Math.min(window.devicePixelRatio, 1.5),
    logging: false,
    ignoreElements: el => el.hasAttribute('data-report-ui'),
    onclone: doc => {
      doc.querySelectorAll<HTMLElement>('[data-private]').forEach(el => {
        const box = doc.createElement('div')
        box.textContent = 'Hidden for privacy'
        box.style.cssText = 'display:grid;place-items:center;border-radius:8px;background:#9ca3af;color:#fff;font:600 13px system-ui'
        box.style.width = `${el.offsetWidth}px`
        box.style.height = `${Math.max(el.offsetHeight, 40)}px`
        el.replaceWith(box)
      })
    },
  })
  return new Promise((resolve, reject) =>
    canvas.toBlob(b => (b ? resolve(b) : reject(new Error('Could not make the screenshot.'))), 'image/png'))
}

type State =
  | { kind: 'closed' }
  | { kind: 'capturing' }
  | { kind: 'ready'; shot: Blob; preview: string }
  | { kind: 'sent'; id: string }

export default function ReportProblem() {
  const [state, setState] = useState<State>({ kind: 'closed' })
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function open() {
    setError('')
    setNote('')
    setState({ kind: 'capturing' })
    try {
      const shot = await capture()
      setState({ kind: 'ready', shot, preview: URL.createObjectURL(shot) })
    } catch (e) {
      setError((e as Error).message)
      setState({ kind: 'closed' })
    }
  }

  function close() {
    if (state.kind === 'ready') URL.revokeObjectURL(state.preview)
    setState({ kind: 'closed' })
  }

  async function send() {
    if (state.kind !== 'ready') return
    setBusy(true)
    setError('')
    try {
      const form = new FormData()
      form.append('screenshot', state.shot, 'screenshot.png')
      form.append('note', note)
      form.append('pageUrl', window.location.pathname)        // the path only, never a query string
      form.append('userAgent', navigator.userAgent)
      form.append('correlationId', getLastCorrelationId() ?? '')
      const r = await api<{ reportId: string }>('/api/support/reports', { method: 'POST', body: form })
      URL.revokeObjectURL(state.preview)
      setState({ kind: 'sent', id: r.reportId })
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <button data-report-ui onClick={() => void open()} disabled={state.kind === 'capturing'}
        className="rounded-lg px-2 py-1 text-sm hover:bg-sunken">
        {state.kind === 'capturing' ? 'Capturing…' : 'Report a problem'}
      </button>
      {error && state.kind === 'closed' && <span role="alert" className="text-sm text-bad">{error}</span>}
      {(state.kind === 'ready' || state.kind === 'sent') && (
        <div data-report-ui role="dialog" aria-modal="true" aria-labelledby="report-title"
          className="fixed inset-0 z-50 grid place-items-center bg-black/50 p-4">
          <div className="w-full max-w-lg space-y-3 rounded-card border border-line bg-surface p-5 shadow-lg">
            <h2 id="report-title" className="text-lg font-semibold">Report a problem</h2>
            {state.kind === 'sent' ? (
              <>
                <p className="text-sm">Thanks. Report <strong>{state.id}</strong> was sent to support.</p>
                <Button onClick={close}>Close</Button>
              </>
            ) : (
              <>
                <p className="text-sm text-muted">This picture of the page will be sent. Personal details are hidden.</p>
                <img src={state.preview} alt="Screenshot that will be sent"
                  className="max-h-60 w-full rounded-lg border border-line object-contain" />
                <label className="block text-sm">What went wrong? (optional; please don't type personal details)
                  <textarea rows={3} maxLength={1000} value={note} onChange={e => setNote(e.target.value)} className={fieldClass} />
                </label>
                {error && <p role="alert" className="text-sm text-bad">{error}</p>}
                <div className="flex justify-end gap-2">
                  <Button type="button" variant="quiet" onClick={close}>Cancel</Button>
                  <Button type="button" disabled={busy} onClick={() => void send()}>{busy ? 'Sending…' : 'Send report'}</Button>
                </div>
              </>
            )}
          </div>
        </div>
      )}
    </>
  )
}