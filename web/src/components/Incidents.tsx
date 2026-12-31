import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { count } from '../lib/research'
import { failureTone, warRoomKey, type IncidentRow, type IncidentView } from '../lib/warroom'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass, SkeletonRows } from './ui'

/** Day 36: the incident log. One incident for each cause; a manager closes it with the cause. */
export function Incidents({ rows, info, openId, onOpen }: { rows: IncidentRow[]; info: WorkspaceInfo; openId: string | null; onOpen: (id: string | null) => void }) {
  const [writing, setWriting] = useState(false)
  const open = rows.filter(r => r.status === 'Open')
  const closed = rows.filter(r => r.status === 'Closed')
  const list = (some: IncidentRow[], label: string) => (
    <ul aria-label={label} className="divide-y divide-line">
      {some.map(r => (
        <li key={r.id} className="py-3 text-sm first:pt-0 last:pb-0">
          <button className="flex w-full flex-wrap items-center gap-x-3 gap-y-1 text-left" aria-expanded={openId === r.id} onClick={() => onOpen(openId === r.id ? null : r.id)}>
            <Chip tone={r.status === 'Open' ? 'bad' : 'neutral'}>{r.status}</Chip>
            <span className="min-w-0 flex-1 basis-56 font-medium break-words hover:underline">{r.title}</span>
            <span className="text-label text-muted">{r.failures > 0 && `${count(r.failures, 'failure')} · `}{formatDateTime(r.openedAt)}</span>
          </button>
          {r.cause && openId !== r.id && <p className="mt-1 text-muted break-words">Cause: {r.cause}</p>}
          {openId === r.id && <IncidentDetail key={r.id} id={r.id} info={info} />}
        </li>
      ))}
    </ul>
  )
  return (
    <Card title={`Incidents: ${open.length === 0 ? 'none open' : `${open.length} open`}`}>
      {open.length === 0 ? <p className="text-sm text-muted">When something fails for good, an incident opens here by itself.</p> : list(open, 'Open incidents')}
      {info.canEdit && (writing
        ? <NewIncident info={info} onDone={id => { setWriting(false); if (id) onOpen(id) }} />
        : <Button variant="quiet" className="mt-3" onClick={() => setWriting(true)}>Write one down</Button>)}
      {closed.length > 0 && (
        <details className="mt-4 border-t border-line pt-3 text-sm" open={closed.some(c => c.id === openId) || undefined}>
          <summary className="cursor-pointer font-medium">Closed ({closed.length})</summary>
          <div className="mt-3">{list(closed, 'Closed incidents')}</div>
        </details>
      )}
    </Card>
  )
}

function IncidentDetail({ id, info }: { id: string; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const path = ws(info.slug, `/war-room/incidents/${id}`)
  const key = [...warRoomKey(info.slug), 'incident', id]
  const q = useQuery({ queryKey: key, queryFn: () => api<IncidentView>(path), refetchInterval: 10_000 })
  const [text, setText] = useState('')
  const [cause, setCause] = useState('')
  const [closing, setClosing] = useState(false)
  const done = (v: IncidentView) => { qc.setQueryData(key, v); void qc.invalidateQueries({ queryKey: warRoomKey(info.slug) }) }
  const note = useMutation({ mutationFn: () => apiPost<IncidentView>(`${path}/notes`, { text }), onSuccess: v => { setText(''); done(v) } })
  const close = useMutation({ mutationFn: () => apiPost<IncidentView>(`${path}/close`, { cause }), onSuccess: v => { setClosing(false); done(v) } })
  if (q.isLoading) return <div className="mt-3"><SkeletonRows rows={2} /></div>
  if (!q.data) return <ErrorNote message={(q.error as Error | null)?.message ?? 'The incident could not be loaded.'} />
  const { incident: i, failures, notes } = q.data
  const still = failures.filter(f => f.state === 'Failed').length
  const error = (note.error ?? close.error) as ApiError | null
  return (
    <div className="mt-3 space-y-4 rounded-lg bg-sunken p-3">
      <p className="text-label text-muted">
        Opened by {i.openedBy}{i.alertNote && ` · Alert: ${i.alertNote}`}{i.closedAt && ` · closed by ${i.closedBy} on ${formatDateTime(i.closedAt)}`}
      </p>
      {i.cause && <p className="break-words"><span className="font-medium">Cause:</span> {i.cause}</p>}
      {failures.length > 0 && (
        <ul aria-label="Failures" className="space-y-1">
          {failures.map((f, n) => (
            <li key={n} className="flex flex-wrap items-center gap-2">
              {f.state && <Chip tone={failureTone[f.state]}>{f.kind === 'pause' && f.state === 'Failed' ? 'Still paused' : f.state === 'Failed' ? 'Still failed' : f.state}</Chip>}
              <span className="min-w-0 break-words">{f.what}</span><span className="text-label text-muted">{formatDateTime(f.at)}</span>
            </li>
          ))}
        </ul>
      )}
      {notes.length > 0 && (
        <ol aria-label="Notes" className="space-y-2 border-l-2 border-line pl-3">
          {notes.map((n, k) => <li key={k}><p className="break-words whitespace-pre-wrap">{n.text}</p><p className="text-label text-muted">{n.by} · {formatDateTime(n.at)}</p></li>)}
        </ol>
      )}
      {info.canEdit && (
        <form className="flex flex-wrap items-end gap-2" onSubmit={(e: FormEvent) => { e.preventDefault(); note.mutate() }}>
          <div className="min-w-0 flex-1 basis-56"><Field label="Add a note"><input className={fieldClass} value={text} maxLength={500} required onChange={e => setText(e.target.value)} /></Field></div>
          <Button type="submit" variant="quiet" disabled={note.isPending}>Add</Button>
        </form>
      )}
      {info.canManage && i.status === 'Open' && (closing ? (
        <form className="space-y-2" onSubmit={(e: FormEvent) => { e.preventDefault(); close.mutate() }}>
          {still > 0 && <p className="rounded-lg bg-warn-soft px-3 py-2 text-warn">{still === 1 ? 'One failure is' : `${still} failures are`} not solved yet. You can close it anyway.</p>}
          <Field label="What was the cause?" hint="One sentence for whoever meets this again."><input className={fieldClass} value={cause} maxLength={500} required onChange={e => setCause(e.target.value)} /></Field>
          <div className="flex gap-2"><Button type="submit" disabled={close.isPending}>Close the incident</Button><Button type="button" variant="quiet" onClick={() => setClosing(false)}>Cancel</Button></div>
        </form>
      ) : <Button onClick={() => setClosing(true)}>Close it</Button>)}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </div>
  )
}

function NewIncident({ info, onDone }: { info: WorkspaceInfo; onDone: (id: string | null) => void }) {
  const qc = useQueryClient()
  const [title, setTitle] = useState('')
  const [text, setText] = useState('')
  const save = useMutation({
    mutationFn: () => apiPost<IncidentView>(ws(info.slug, '/war-room/incidents'), { title, text }),
    onSuccess: v => { void qc.invalidateQueries({ queryKey: warRoomKey(info.slug) }); onDone(v.incident.id) },
  })
  const error = save.error as ApiError | null
  return (
    <form className="mt-3 max-w-prose space-y-3 border-t border-line pt-3" onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }}>
      <Field label="What is broken?"><input className={fieldClass} value={title} maxLength={160} required onChange={e => setTitle(e.target.value)} /></Field>
      <Field label="What happened?"><textarea className={fieldClass} rows={3} value={text} maxLength={500} required onChange={e => setText(e.target.value)} /></Field>
      {error && <ErrorNote message={error.message} details={error.details} />}
      <div className="flex gap-2"><Button type="submit" disabled={save.isPending}>Save</Button><Button type="button" variant="quiet" onClick={() => onDone(null)}>Cancel</Button></div>
    </form>
  )
}
