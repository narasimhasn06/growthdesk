import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { clipChip, clipLimits, clipText, clock, spanSeconds, type Clip, type ClipLine, type ClipWords } from '../lib/clips'
import { CopyButton } from './CopyButton'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass } from './ui'

type Action = 'approve' | 'posted' | 'skip' | 'reopen'

/** Day 34: one clip: what is said in it, the words that go with it, and what a manager may do. */
export function ClipCard({ c, lines, info, refresh }: { c: Clip; lines: ClipLine[]; info: WorkspaceInfo; refresh: () => Promise<unknown> }) {
  const [editing, setEditing] = useState<number | null>(null)   // the version this person has read; a change by someone else meanwhile is refused
  const path = ws(info.slug, `/content/clips/${c.id}`)
  const act = useMutation({ mutationFn: (action: Action) => apiPost<Clip>(`${path}/${action}`, { version: c.version }), onSettled: refresh })
  const error = act.error as ApiError | null
  const chip = clipChip(c)
  const busy = act.isPending
  return (
    <Card className={c.status === 'Skipped' ? 'opacity-60' : ''}>
      <div className="space-y-3 text-sm">
        <div className="flex flex-wrap items-start gap-3">
          <div className="min-w-0 flex-1 basis-48">
            <h3 className="text-base font-semibold break-words">{c.title}</h3>
            <p className="text-label text-muted">{clock(lines[c.from - 1].start)} to {clock(lines[c.to - 1].end)} · {Math.round(c.seconds)} seconds · {c.from === c.to ? `sentence ${c.from}` : `sentences ${c.from} to ${c.to}`}</p>
          </div>
          <Chip tone={chip.tone}>{chip.label}</Chip>
        </div>
        {c.problem && c.status === 'Draft' && <ErrorNote message={`Held: ${c.problem}`} details={info.canManage ? ['Edit it, or skip it.'] : undefined} />}
        {c.note && c.status === 'Draft' && <p className="rounded-lg bg-warn-soft px-3 py-2 text-warn">{c.note}</p>}
        {editing !== null
          ? <ClipForm lines={lines} first={c} save={words => apiSend<Clip>('PUT', path, { ...words, version: editing })} onDone={() => { setEditing(null); void refresh() }} onCancel={() => setEditing(null)}
              hint={c.status === 'Approved' ? 'It becomes a draft again when you save it.' : undefined} />
          : (
            <>
              <p><span className="text-label text-muted">On the picture</span><br /><span className="font-semibold break-words">{c.hook}</span></p>
              <blockquote aria-label="What is said" className="border-l-2 border-line pl-3 text-muted">{lines.slice(c.from - 1, c.to).map(l => l.text).join(' ')}</blockquote>
              <div className="space-y-1 rounded-lg bg-sunken p-3">
                <p className="whitespace-pre-wrap break-words">{c.caption}</p>
                {c.hashtags && <p className="text-brand break-words">{c.hashtags}</p>}
              </div>
              {error && <ErrorNote message={error.message} details={error.details} />}
              <div className="flex flex-wrap items-center gap-2">
                {info.canManage && c.status === 'Draft' && !c.problem && <Button disabled={busy} onClick={() => act.mutate('approve')}>Approve</Button>}
                {info.canManage && c.status === 'Approved' && <Button disabled={busy} onClick={() => act.mutate('posted')}>Mark as posted</Button>}
                <CopyButton label="Copy caption" text={clipText(c)} />
                {info.canManage && (
                  <>
                    {(c.status === 'Draft' || c.status === 'Approved') && <Button variant="quiet" disabled={busy} onClick={() => setEditing(c.version)}>Edit</Button>}
                    {(c.status === 'Draft' || c.status === 'Approved') && <Button variant="quiet" disabled={busy} onClick={() => act.mutate('skip')}>Skip</Button>}
                    {c.status !== 'Draft' && <Button variant="quiet" disabled={busy} onClick={() => act.mutate('reopen')}>{c.status === 'Posted' ? 'Not posted after all' : 'Back to draft'}</Button>}
                  </>
                )}
              </div>
            </>
          )}
        <p className="text-label text-muted">
          {c.by === 'ai' ? 'Chosen by the AI' : c.by === 'ai, edited' ? 'Chosen by the AI, edited by the team' : 'Added by the team'}
          {c.why && `: ${c.why}`}
          {c.checkedBy && ` · checked by ${c.checkedBy}`}
          {c.decidedBy && c.decidedAt && ` · ${c.status.toLowerCase()} by ${c.decidedBy}, ${formatDateTime(c.decidedAt)} your time`}
        </p>
      </div>
    </Card>
  )
}

const short = (l: ClipLine, i: number) => `${i + 1}. ${clock(l.start)} ${l.text.length > 70 ? `${l.text.slice(0, 70)}…` : l.text}`

export function ClipForm({ lines, first, save, onDone, onCancel, hint }: {
  lines: ClipLine[]; first: ClipWords; save: (words: ClipWords) => Promise<unknown>; onDone: () => void; onCancel: () => void; hint?: string
}) {
  const [w, setW] = useState<ClipWords>({ from: first.from, to: first.to, title: first.title, hook: first.hook, caption: first.caption, hashtags: first.hashtags })
  const send = useMutation({ mutationFn: () => save(w), onSuccess: onDone })
  const error = send.error as ApiError | null
  const change = (c: Partial<ClipWords>) => setW(x => ({ ...x, ...c }))
  const seconds = spanSeconds(lines, w.from, w.to)
  const fits = seconds !== null && seconds >= clipLimits.min && seconds <= clipLimits.max
  return (
    <form className="space-y-3" onSubmit={e => { e.preventDefault(); send.mutate() }}>
      <Field label="First sentence">
        <select className={fieldClass} value={w.from} onChange={e => change({ from: Number(e.target.value) })}>{lines.map((l, i) => <option key={i} value={i + 1}>{short(l, i)}</option>)}</select>
      </Field>
      <Field label="Last sentence">
        <select className={fieldClass} value={w.to} onChange={e => change({ to: Number(e.target.value) })}>{lines.map((l, i) => <option key={i} value={i + 1}>{short(l, i)}</option>)}</select>
      </Field>
      <p role="status" className={fits ? 'text-muted' : 'text-bad'}>
        {seconds === null ? 'The last sentence comes before the first.' : `${seconds.toFixed(1)} seconds${fits ? '' : `; a clip lasts ${clipLimits.min} to ${clipLimits.max}`}`}
      </p>
      <Field label="Title"><input className={fieldClass} value={w.title} maxLength={clipLimits.title} required onChange={e => change({ title: e.target.value })} /></Field>
      <Field label="Hook, at the top of the picture" hint={`${w.hook.length} of ${clipLimits.hook} characters`}><input className={fieldClass} value={w.hook} maxLength={clipLimits.hook} required onChange={e => change({ hook: e.target.value })} /></Field>
      <Field label="Caption" hint={`${w.caption.length} of ${clipLimits.caption} characters`}><textarea className={fieldClass} rows={3} value={w.caption} maxLength={clipLimits.caption} required onChange={e => change({ caption: e.target.value })} /></Field>
      <Field label="Hashtags" hint="At most 5, with a space between them"><input className={fieldClass} value={w.hashtags} maxLength={300} onChange={e => change({ hashtags: e.target.value })} /></Field>
      {hint && <p className="text-muted">{hint}</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
      <div className="flex gap-2">
        <Button type="submit" disabled={send.isPending || !fits}>Save</Button>
        <Button type="button" variant="quiet" onClick={onCancel}>Cancel</Button>
      </div>
    </form>
  )
}
