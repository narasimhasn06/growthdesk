import { useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Incidents } from '../components/Incidents'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass, PageHeader, SkeletonRows } from '../components/ui'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import {
  kindLabel, stateTone, waitingLabel, warRoomKey,
  type AutomationRow, type FailedKind, type FailedRow, type PauseRow, type ReplayResult, type ResumeResult, type WarRoomView,
} from '../lib/warroom'

/** Day 36: what is broken, and what the team can do about it. */
export default function WarRoomPage() {
  return <WorkspaceGate>{info => <WarRoom key={info.slug} info={info} />}</WorkspaceGate>
}

function WarRoom({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [sp, setSp] = useSearchParams()
  const q = useQuery({ queryKey: warRoomKey(info.slug), queryFn: () => api<WarRoomView>(ws(info.slug, '/war-room')), refetchInterval: 10_000 })
  const sample = useMutation({
    mutationFn: () => apiPost<{ id: string; message: string }>(ws(info.slug, '/war-room/sample')),
    onSettled: () => qc.invalidateQueries({ queryKey: warRoomKey(info.slug) }),
  })
  const v = q.data
  return (
    <section className="max-w-6xl space-y-5">
      <PageHeader title="War room" subtitle="What is broken, and what to do about it: replay it, pause the automation, write down the cause"
        actions={info.canManage && v?.sampleReady && <Button variant="quiet" disabled={sample.isPending} onClick={() => sample.mutate()}>{sample.isPending ? 'Breaking something…' : 'Make a sample failure'}</Button>} />
      {sample.data && <p role="status" className="rounded-lg bg-info-soft px-3 py-2 text-sm text-info">{sample.data.message}</p>}
      {sample.error && <ErrorNote message={(sample.error as Error).message} />}
      {!v ? (q.isLoading ? <SkeletonRows rows={6} /> : <ErrorNote message={(q.error as Error | null)?.message ?? 'The war room could not be loaded.'} />) : (
        <>
          <Incidents rows={v.incidents} info={info} openId={sp.get('incident')} onOpen={id => setSp(id ? { incident: id } : {}, { replace: true })} />
          <Failed rows={v.failed} info={info} paused={v.automations.filter(a => a.state === 'Paused').map(a => a.key)} />
          <Automations rows={v.automations} info={info} />
          <Pauses rows={v.pauses} />
        </>
      )}
    </section>
  )
}

function Failed({ rows, info, paused }: { rows: FailedRow[]; info: WorkspaceInfo; paused: string[] }) {
  const qc = useQueryClient()
  const replay = useMutation({
    mutationFn: (x: { kind: FailedKind; id?: string }) => apiPost<ReplayResult>(ws(info.slug, '/war-room/replay'), x),
    onSettled: () => Promise.all([qc.invalidateQueries({ queryKey: warRoomKey(info.slug) }), qc.invalidateQueries({ queryKey: ['commerce', info.slug] })]),
  })
  const kinds = [...new Set(rows.map(r => r.kind))]
  return (
    <Card title={`Failed webhooks: ${rows.length === 0 ? 'none' : rows.length}`}>
      {replay.data && <p role="status" className="mb-3 rounded-lg bg-info-soft px-3 py-2 text-sm text-info">{replay.data.message}</p>}
      {replay.error && <div className="mb-3"><ErrorNote message={(replay.error as ApiError).message} /></div>}
      {rows.length === 0 && <p className="text-sm text-muted">Nothing waits for a replay.</p>}
      {kinds.map(kind => {
        const some = rows.filter(r => r.kind === kind)
        return (
          <div key={kind} className="border-t border-line py-3 first-of-type:border-0 first-of-type:pt-0 last:pb-0">
            <div className="mb-2 flex flex-wrap items-center gap-2 text-sm">
              <h3 className="font-medium">{kindLabel[kind]}</h3>
              {paused.includes(kind) && <Chip tone="warn">Paused: a replay waits until Resume</Chip>}
              {info.canManage && some.length > 1 && <Button variant="quiet" className="ml-auto" disabled={replay.isPending} onClick={() => replay.mutate({ kind })}>Replay all {some.length}</Button>}
            </div>
            <ul aria-label={kindLabel[kind]} className="space-y-3">
              {some.map(r => (
                <li key={r.id} className="flex flex-wrap items-start gap-x-3 gap-y-2 text-sm">
                  <div className="min-w-0 flex-1 basis-64 space-y-0.5">
                    <p className="flex flex-wrap items-center gap-2"><Chip tone={r.status === 'Dead' ? 'bad' : 'warn'}>{r.status === 'Dead' ? 'Waits for you' : 'Tries again'}</Chip><span className="font-medium break-all">{r.what}</span>{r.sample && <Chip>Sample</Chip>}</p>
                    {r.reason && <p className="text-muted break-words">{r.reason}</p>}
                    <p className="text-label text-muted">
                      {formatDateTime(r.at)}{r.attempts > 1 && ` · ${r.attempts} tries`}{r.nextAt && !paused.includes(kind) && ` · next try ${formatDateTime(r.nextAt)}`}
                    </p>
                  </div>
                  {info.canManage && <Button variant="quiet" aria-label={`Replay ${r.what}`} disabled={replay.isPending} onClick={() => replay.mutate({ kind, id: r.id })}>Replay</Button>}
                </li>
              ))}
            </ul>
          </div>
        )
      })}
    </Card>
  )
}

function Automations({ rows, info }: { rows: AutomationRow[]; info: WorkspaceInfo }) {
  const on = rows.filter(r => r.state !== 'Off').sort((a, b) => Number(b.state === 'Paused') - Number(a.state === 'Paused'))
  const off = rows.filter(r => r.state === 'Off')
  const [outcome, setOutcome] = useState<string | null>(null)
  return (
    <Card title={`Automations: ${on.filter(a => a.state === 'Paused').length} paused, ${on.filter(a => a.state === 'Running').length} running`}>
      {outcome && <p role="status" className="mb-3 rounded-lg bg-info-soft px-3 py-2 text-sm text-info">{outcome}</p>}
      <ul aria-label="Automations" className="divide-y divide-line">{on.map(a => <Automation key={a.key} a={a} info={info} say={setOutcome} />)}</ul>
      {off.length > 0 && <p className="mt-3 border-t border-line pt-3 text-label text-muted">Switched off in their own settings: {off.map(a => a.name).join(', ')}.</p>}
      <p className="mt-2 text-label text-muted">The AI agents have a stop switch of their own on the <Link to="/agents" className="underline">Agents</Link> page.</p>
    </Card>
  )
}

function Automation({ a, info, say }: { a: AutomationRow; info: WorkspaceInfo; say: (text: string | null) => void }) {
  const qc = useQueryClient()
  const [asking, setAsking] = useState(false)
  const [reason, setReason] = useState('')
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: warRoomKey(info.slug) }), qc.invalidateQueries({ queryKey: ['journeys', info.slug] })])
  const pause = useMutation({
    mutationFn: () => apiPost<AutomationRow>(ws(info.slug, '/war-room/pause'), { key: a.key, reason }),
    onSuccess: () => { setAsking(false); setReason(''); say(null) }, onSettled: refresh,
  })
  const resume = useMutation({
    mutationFn: () => apiPost<ResumeResult>(ws(info.slug, '/war-room/resume'), { key: a.key }),
    onSuccess: r => say(`${r.automation.name} resumed. ${r.outcome}`), onSettled: refresh,
  })
  const error = (pause.error ?? resume.error) as ApiError | null
  const paused = a.state === 'Paused'
  return (
    <li className="space-y-2 py-3 text-sm first:pt-0 last:pb-0">
      <div className="flex flex-wrap items-start gap-x-3 gap-y-2">
        <div className="min-w-0 flex-1 basis-64 space-y-0.5">
          <p className="flex flex-wrap items-center gap-2">
            <Chip tone={stateTone[a.state]}>{a.state}</Chip>
            <Link to={a.page} className="font-medium break-words hover:underline">{a.name}</Link>
            {paused && a.kind !== 'LeftOut' && <span className="text-label text-muted">{waitingLabel(a)}</span>}
          </p>
          {paused
            ? <><p className="break-words">{a.reason}</p><p className="text-label text-muted">{a.pausedBy} · {a.pausedAt && formatDateTime(a.pausedAt)} · On resume: {a.onResume}</p></>
            : <p className="text-label text-muted">If paused: {a.whilePaused}</p>}
        </div>
        {paused
          ? info.canManage && <Button aria-label={`Resume ${a.name}`} disabled={resume.isPending} onClick={() => resume.mutate()}>Resume</Button>
          : info.canEdit && !asking && <Button variant="quiet" aria-label={`Pause ${a.name}`} onClick={() => setAsking(true)}>Pause</Button>}
      </div>
      {asking && !paused && (
        <form className="flex flex-wrap items-end gap-2 rounded-lg bg-sunken p-3" onSubmit={(e: FormEvent) => { e.preventDefault(); pause.mutate() }}>
          <div className="min-w-0 flex-1 basis-56">
            <Field label="Why?" hint={`${a.whilePaused} On resume: ${a.onResume}`}><input className={fieldClass} value={reason} maxLength={200} required autoFocus onChange={e => setReason(e.target.value)} /></Field>
          </div>
          <Button type="submit" variant="danger" disabled={pause.isPending}>Pause it</Button>
          <Button type="button" variant="quiet" onClick={() => setAsking(false)}>Cancel</Button>
        </form>
      )}
      {paused && !info.canManage && info.canEdit && <p className="text-label text-muted">A manager resumes it.</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </li>
  )
}

function Pauses({ rows }: { rows: PauseRow[] }) {
  const past = rows.filter(r => r.resumedAt)
  if (past.length === 0) return null
  return (
    <details className="rounded-card border border-line bg-surface p-4 text-sm">
      <summary className="cursor-pointer font-medium">Earlier pauses ({past.length})</summary>
      <ul className="mt-3 divide-y divide-line">
        {past.map((p, i) => (
          <li key={i} className="space-y-0.5 py-2">
            <p className="break-words"><span className="font-medium">{p.name}</span>: {p.reason}</p>
            <p className="text-label text-muted">{p.pausedBy}, {formatDateTime(p.pausedAt)} → {p.resumedBy}, {formatDateTime(p.resumedAt!)}. {p.outcome}</p>
          </li>
        ))}
      </ul>
    </details>
  )
}
