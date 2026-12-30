import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiAction, apiDelete, apiPutAction, apiSend, apiPost, type ApiError } from '../lib/api'
import { dayLabel } from '../lib/bookings'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import { count, kinds, maxRivalPages, shortUrl, type Rival, type RivalPage, type RivalReport, type RivalsView } from '../lib/research'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, fieldClass, SkeletonRows } from './ui'

/** Day 35: competitors, and what changed on their pages, a week at a time. */
export function Rivals({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [week, setWeek] = useState<string | null>(null)   // null: the newest summary
  const q = useQuery({
    queryKey: ['rivals', info.slug, week], queryFn: () => api<RivalsView>(ws(info.slug, `/research/rivals${week ? `?week=${week}` : ''}`)), placeholderData: before => before,
    refetchInterval: query => query.state.data?.report?.status === 'Waiting' ? 3_000 : 60_000,
  })
  const refresh = () => qc.invalidateQueries({ queryKey: ['rivals', info.slug] })
  const read = useMutation({ mutationFn: () => apiAction(ws(info.slug, '/research/rivals/read')), onSuccess: () => setWeek(null), onSettled: refresh })
  const weekly = useMutation({ mutationFn: (on: boolean) => apiPutAction(ws(info.slug, '/research/rivals/weekly'), { on }), onSettled: refresh })
  const v = q.data
  if (q.isLoading) return <SkeletonRows rows={4} />
  if (!v) return <ErrorNote message={(q.error as Error | null)?.message ?? 'The competitors could not be loaded.'} />
  const error = (read.error ?? weekly.error) as ApiError | null
  const r = v.report
  return (
    <div className="space-y-5">
      {!v.aiOn && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">AI is off. The lines that changed are still found; only the summary is missing.</p>}
      <div className="flex flex-wrap items-center gap-3 text-sm">
        {v.weeks.length > 0 && (
          <label className="flex items-center gap-2 whitespace-nowrap">Week of
            <select className={`${fieldClass} w-auto`} value={r?.week ?? ''} onChange={e => setWeek(e.target.value)}>{v.weeks.map(w => <option key={w} value={w}>{formatDate(w)}</option>)}</select>
          </label>
        )}
        {info.canManage && v.rivals.length > 0 && (
          <>
            <Button disabled={read.isPending || r?.status === 'Waiting'} onClick={() => read.mutate()}>Read them now</Button>
            <label className="flex items-center gap-2">
              <input type="checkbox" checked={v.weekly} disabled={weekly.isPending} onChange={e => weekly.mutate(e.target.checked)} />
              Every Monday from 7am ({v.timeZone})
            </label>
          </>
        )}
        {!info.canManage && <span className="text-muted">{v.weekly ? 'Read every Monday' : 'Read when a manager asks for it'}</span>}
      </div>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {r ? <Report r={r} /> : <EmptyState title="No summary yet" hint={v.rivals.length === 0 ? 'Add a competitor first.' : info.canManage ? '“Read them now” reads their pages and says what changed.' : 'A manager starts the first reading.'} />}
      <RivalList v={v} info={info} refresh={refresh} />
    </div>
  )
}

function Report({ r }: { r: RivalReport }) {
  if (r.status === 'Waiting') return <p role="status" className="rounded-card border border-line bg-surface p-4 text-sm">The pages are being read. The summary shows up here by itself, usually within a minute.</p>
  const unread = r.changes.filter(c => c.problem)
  const changed = r.changes.filter(c => c.added.length + c.removed.length > 0).length
  return (
    <>
      <Card title={`Week of ${dayLabel(r.week)}: ${count(changed, 'page')} changed, ${r.changes.length} read`}>
        {r.note && <p className="mb-3 rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">{r.note}</p>}
        {r.points.length === 0
          ? !r.note && <p className="text-sm">Nothing changed on the pages that were read.</p>
          : (
            <ul aria-label="Summary" className="divide-y divide-line">
              {r.points.map((p, i) => (
                <li key={i} className="flex flex-wrap items-start gap-x-3 gap-y-1 py-3 text-sm first:pt-0 last:pb-0">
                  <span className="w-24 shrink-0"><Chip tone={kinds[p.kind].tone}>{kinds[p.kind].label}</Chip></span>
                  <div className="min-w-0 flex-1 basis-64 space-y-1">
                    <p className="font-medium break-words">{p.says}</p>
                    <blockquote className={`border-l-2 border-line pl-2 text-muted break-words ${p.kind === 'Gone' ? 'line-through' : ''}`}>{p.quote}</blockquote>
                    <p className="text-label text-muted break-all">{shortUrl(p.url)}</p>
                  </div>
                </li>
              ))}
            </ul>
          )}
        <p className="mt-3 text-label text-muted">
          {r.at && `Read ${formatDateTime(r.at)}`} · {r.by}{r.model && ` · written by ${r.model}`}{r.checkedBy && ` · checked by ${r.checkedBy}`}{r.aiCostUsd != null && r.aiCostUsd > 0 && ` · about $${r.aiCostUsd.toFixed(4)}`}
        </p>
      </Card>
      {unread.length > 0 && <ErrorNote message={`${count(unread.length, 'page')} could not be read`} details={unread.map(c => `${shortUrl(c.url)}: ${c.problem}`)} />}
      <details className="rounded-card border border-line bg-surface p-4 text-sm">
        <summary className="cursor-pointer font-medium">Every line that changed</summary>
        <ul className="mt-3 space-y-4">{r.changes.filter(c => !c.problem).map(c => <li key={c.url} className="min-w-0"><Changes c={c} /></li>)}</ul>
      </details>
    </>
  )
}

function Changes({ c }: { c: RivalPage }) {
  return (
    <div className="space-y-1">
      <p className="font-medium break-words">{c.rival} <span className="font-normal text-muted break-all">· {shortUrl(c.url)}</span></p>
      <p className="text-label text-muted">{c.since ? `Compared with the week of ${formatDate(c.since)}` : 'Read for the first time. Changes show from next week on.'}</p>
      {c.since && c.added.length + c.removed.length === 0 && <p>No line changed.</p>}
      {c.added.map((l, i) => <p key={`a${i}`} className="rounded bg-ok-soft px-2 py-0.5 break-words"><span className="font-semibold text-ok" aria-label="New">+</span> {l}</p>)}
      {c.removed.map((l, i) => <p key={`r${i}`} className="rounded bg-bad-soft px-2 py-0.5 break-words"><span className="font-semibold text-bad" aria-label="Gone">−</span> {l}</p>)}
    </div>
  )
}

function RivalList({ v, info, refresh }: { v: RivalsView; info: WorkspaceInfo; refresh: () => Promise<void> }) {
  const [editing, setEditing] = useState<string | null>(null)   // an id, or "new"
  const done = () => { setEditing(null); void refresh() }
  return (
    <Card title="Who is followed">
      {v.rivals.length === 0 && editing !== 'new' && <p className="text-sm text-muted">Nobody yet.</p>}
      <ul aria-label="Competitors" className="divide-y divide-line">
        {v.rivals.map(r => (
          <li key={r.id} className="py-3 text-sm first:pt-0">
            {editing === r.id ? <RivalForm r={r} info={info} onDone={done} onCancel={() => setEditing(null)} /> : (
              <div className="flex flex-wrap items-start gap-3">
                <div className="min-w-0 flex-1 basis-56">
                  <p className="flex flex-wrap items-center gap-2 font-medium">{r.name}{r.demo && <Chip tone="info">Invented for the demo</Chip>}</p>
                  {r.pages.map(p => <p key={p} className="text-muted break-all">{r.demo ? shortUrl(p) : <a href={p} target="_blank" rel="noreferrer" className="hover:underline">{shortUrl(p)}</a>}</p>)}
                </div>
                {info.canManage && <Button variant="quiet" aria-label={`Change ${r.name}`} onClick={() => setEditing(r.id)}>Change</Button>}
              </div>
            )}
          </li>
        ))}
      </ul>
      {info.canManage && (editing === 'new'
        ? <div className="border-t border-line pt-3"><RivalForm info={info} onDone={done} onCancel={() => setEditing(null)} /></div>
        : <Button variant="quiet" className="mt-2" onClick={() => setEditing('new')}>Add a competitor</Button>)}
    </Card>
  )
}

function RivalForm({ r, info, onDone, onCancel }: { r?: Rival; info: WorkspaceInfo; onDone: () => void; onCancel: () => void }) {
  const path = ws(info.slug, '/research/rivals')
  const [name, setName] = useState(r?.name ?? '')
  const [pages, setPages] = useState((r?.pages ?? []).join('\n'))
  const [removing, setRemoving] = useState(false)
  const save = useMutation({
    mutationFn: () => {
      const body = { name, pages: pages.split('\n').map(p => p.trim()).filter(Boolean) }
      return r ? apiSend<Rival>('PUT', `${path}/${r.id}`, body) : apiPost<Rival>(path, body)
    },
    onSuccess: onDone,
  })
  const remove = useMutation({ mutationFn: () => apiDelete(`${path}/${r!.id}`), onSuccess: onDone })
  const error = (save.error ?? remove.error) as ApiError | null
  const submit = (e: FormEvent) => { e.preventDefault(); save.mutate() }
  return (
    <form className="max-w-prose space-y-3" onSubmit={submit}>
      <Field label="Name"><input className={fieldClass} value={name} maxLength={80} required onChange={e => setName(e.target.value)} /></Field>
      <Field label="Pages" hint={`One address a line, at most ${maxRivalPages}. Pages with prices, offers or news say the most. Only public pages, and only if the site's robots.txt allows it.`}>
        <textarea className={fieldClass} rows={3} value={pages} required autoCapitalize="none" autoCorrect="off" onChange={e => setPages(e.target.value)} />
      </Field>
      {error && <ErrorNote message={error.message} details={error.details} />}
      <div className="flex flex-wrap items-center gap-2">
        <Button type="submit" disabled={save.isPending}>Save</Button>
        <Button type="button" variant="quiet" onClick={onCancel}>Cancel</Button>
        {r && (removing
          ? <Button type="button" variant="danger" disabled={remove.isPending} onClick={() => remove.mutate()}>Yes, remove {r.name}</Button>
          : <Button type="button" variant="quiet" onClick={() => setRemoving(true)}>Remove</Button>)}
      </div>
    </form>
  )
}
