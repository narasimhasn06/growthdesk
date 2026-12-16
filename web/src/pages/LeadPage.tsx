import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { money, ws, type LeadDetail, type LeadScore, type Member, type Pipeline, type WorkspaceInfo } from '../lib/crm'
import { TemperatureChip } from '../components/Score'
import { formatDateTime } from '../lib/format'
import type { LeadQualify } from '../lib/ai'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, LinkButton, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function LeadPage() {
  return <WorkspaceGate>{info => <Lead key={info.slug} info={info} />}</WorkspaceGate>
}

const kindTone = { Open: 'info', Won: 'ok', Lost: 'bad' } as const

function Lead({ info }: { info: WorkspaceInfo }) {
  const { id = '' } = useParams()
  const qc = useQueryClient()
  const key = ['lead', info.slug, id]
  const lead = useQuery({ queryKey: key, queryFn: () => api<LeadDetail>(ws(info.slug, `/leads/${id}`)) })
  const pipelines = useQuery({ queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')) })
  const members = useQuery({
    queryKey: ['members', info.slug], queryFn: () => api<Member[]>(ws(info.slug, '/members')), enabled: info.canManage,
  })
  const done = (data: LeadDetail) => {
    qc.setQueryData(key, data)
    qc.invalidateQueries({ queryKey: ['leads', info.slug] })
    qc.invalidateQueries({ queryKey: ['workspaces'] })
  }
  const move = useMutation({ mutationFn: (stageId: string) => apiPost<LeadDetail>(ws(info.slug, `/leads/${id}/move`), { stageId }), onSuccess: done })
  const assign = useMutation({ mutationFn: (memberId: string | null) => apiPost<LeadDetail>(ws(info.slug, `/leads/${id}/assign`), { memberId }), onSuccess: done })

  if (lead.isLoading) return <SkeletonRows rows={4} />
  if (lead.error) {
    const e = lead.error as ApiError
    return e.status === 404
      ? <EmptyState title="Lead not found" hint="It may belong to another workspace, or be assigned to someone else." action={<LinkButton to="/pipeline">Back to pipeline</LinkButton>} />
      : <ErrorNote message={e.message} />
  }
  const { lead: l, notes, history } = lead.data!
  const pipeline = pipelines.data?.find(p => p.id === l.pipelineId)
  const actionError = (move.error ?? assign.error) as ApiError | null

  return (
    <section className="max-w-4xl space-y-4">
      <PageHeader title={l.title} subtitle={`${pipeline?.name ?? 'Pipeline'} · ${l.source}`} />
      <div className="grid gap-4 md:grid-cols-2">
        <Card title="Where it stands">
          <div className="space-y-3 text-sm">
            <p className="flex flex-wrap items-center gap-2"><Chip tone={kindTone[l.stageKind]}>{l.stageName}</Chip>
              <span className="text-muted">since {formatDateTime(l.stageChangedAt)}</span></p>
            <p>Contact: <Link to={`/contacts/${l.contactId}`} className="font-medium text-brand hover:underline">{l.contactName}</Link></p>
            <p>Value: <span className="font-medium">{money(l.value, info.currency)}</span></p>
            <p>Assigned to: <span className="font-medium">{l.assignedName ?? 'Nobody'}</span></p>
            {info.canEdit && pipeline && (
              <Field label="Move to stage">
                <select className={fieldClass} value={l.stageId} disabled={move.isPending} onChange={e => move.mutate(e.target.value)}>
                  {[...pipeline.stages].sort((a, b) => a.position - b.position).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
                </select>
              </Field>
            )}
            {info.canManage && members.data && (
              <Field label="Assign to">
                <select className={fieldClass} value={l.assignedMemberId ?? ''} disabled={assign.isPending}
                  onChange={e => assign.mutate(e.target.value || null)}>
                  <option value="">Nobody</option>
                  {members.data.filter(m => m.active && m.role !== 'Viewer').map(m => <option key={m.id} value={m.id}>{m.displayName} ({m.role})</option>)}
                </select>
              </Field>
            )}
            {actionError && <ErrorNote message={actionError.message} details={actionError.details} />}
          </div>
        </Card>
        {info.canEdit
          ? <EditLead info={info} id={id} title={l.title} value={l.value} onSaved={done} />
          : <Card title="Details"><p className="text-sm text-muted">Your role here is read-only.</p></Card>}
      </div>
      <ScoreCard info={info} id={id} stageKind={l.stageKind} />
      <QualifyCard info={info} id={id} />
      {notes && (
        <Card title="Notes">
          <p className="whitespace-pre-wrap text-sm">{notes}</p>
        </Card>
      )}
      <Card title="Stage history">
        <ol className="space-y-2 text-sm">
          {history.map((h, i) => (
            <li key={i} className="flex flex-wrap gap-x-2">
              <span className="text-muted">{formatDateTime(h.at)}</span>
              <span>{h.fromStage ? <>{h.fromStage} → <b>{h.toStage}</b></> : <>Created in <b>{h.toStage}</b></>}</span>
              <span className="text-muted">by {h.by}</span>
            </li>
          ))}
        </ol>
      </Card>
    </section>
  )
}

function ScoreCard({ info, id, stageKind }: { info: WorkspaceInfo; id: string; stageKind: string }) {
  const qc = useQueryClient()
  const key = ['lead-score', info.slug, id]
  const score = useQuery({ queryKey: key, queryFn: () => api<LeadScore>(ws(info.slug, `/leads/${id}/score`)) })
  const rescore = useMutation({
    mutationFn: () => apiPost<LeadScore>(ws(info.slug, `/leads/${id}/rescore`)),
    onSuccess: data => {
      qc.setQueryData(key, data)
      qc.invalidateQueries({ queryKey: ['lead', info.slug, id] })
      qc.invalidateQueries({ queryKey: ['leads', info.slug] })
      // an AI reason, when AI is on, arrives a few seconds later
      setTimeout(() => qc.invalidateQueries({ queryKey: key }), 6000)
    },
  })
  if (score.isLoading) return <Card title="Score"><SkeletonRows rows={2} /></Card>
  if (score.error) return <Card title="Score"><ErrorNote message={(score.error as Error).message} /></Card>
  const s = score.data!
  const stale = s.liveScore !== s.score
  return (
    <Card title="Score">
      <div className="space-y-3 text-sm">
        <p className="flex flex-wrap items-center gap-2">
          <TemperatureChip temperature={s.temperature} score={s.score} />
          <span className="text-muted">Hot from {s.hotAt}, Warm from {s.warmAt}{stageKind !== 'Open' && ' · closed leads keep their last score'}</span>
        </p>
        {s.reason && (
          <p>{s.reason}{' '}
            <span className="text-label text-muted">({s.reasonBy === 'ai' ? 'written by AI from the rules below' : 'from the rules'}{s.scoredAt && `, ${formatDateTime(s.scoredAt)}`})</span>
          </p>
        )}
        <div>
          <p className="text-label text-muted">Rules matching now{stale && ` (would score ${s.liveScore}: press Rescore)`}</p>
          {s.hits.length === 0 ? <p className="text-muted">None.</p> : (
            <ul className="mt-1 flex flex-wrap gap-1">
              {s.hits.map(h => <li key={h.label}><Chip tone={h.points >= 0 ? 'ok' : 'bad'}>{h.label} {h.points >= 0 ? '+' : ''}{h.points}</Chip></li>)}
            </ul>
          )}
        </div>
        {info.canEdit && <Button variant="quiet" disabled={rescore.isPending} onClick={() => rescore.mutate()}>{rescore.isPending ? 'Rescoring…' : 'Rescore'}</Button>}
        {rescore.error && <ErrorNote message={(rescore.error as Error).message} />}
      </div>
    </Card>
  )
}

function EditLead({ info, id, title, value, onSaved }: {
  info: WorkspaceInfo; id: string; title: string; value: number | null; onSaved: (d: LeadDetail) => void
}) {
  const [form, setForm] = useState({ title, value: value == null ? '' : String(value) })
  const save = useMutation({
    mutationFn: () => apiSend<LeadDetail>('PUT', ws(info.slug, `/leads/${id}`), { title: form.title, value: form.value === '' ? null : Number(form.value) }),
    onSuccess: onSaved,
  })
  const dirty = form.title !== title || form.value !== (value == null ? '' : String(value))
  const error = save.error as ApiError | null
  return (
    <Card title="Details">
      <form className="space-y-3" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <Field label="Title"><input required maxLength={160} className={fieldClass} value={form.title} onChange={e => setForm(f => ({ ...f, title: e.target.value }))} /></Field>
        <Field label={`Value (${info.currency})`}><input type="number" min={0} className={fieldClass} value={form.value} onChange={e => setForm(f => ({ ...f, value: e.target.value }))} /></Field>
        {error && <ErrorNote message={error.message} details={error.details} />}
        <Button type="submit" disabled={!dirty || save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button>
      </form>
    </Card>
  )
}

const qualifyLabel = { Asking: 'Being asked', Qualified: 'Qualified', HandedOver: 'Handed to a person' } as const
const qualifyTone = { Asking: 'info', Qualified: 'ok', HandedOver: 'warn' } as const

/** Day 11: what the AI texter learned from this lead's replies. */
function QualifyCard({ info, id }: { info: WorkspaceInfo; id: string }) {
  const q = useQuery({
    queryKey: ['qualify', info.slug, id], queryFn: () => api<LeadQualify>(ws(info.slug, `/leads/${id}/qualify`)), refetchInterval: 15_000,
  })
  if (q.isLoading || q.error || !q.data) return null
  const d = q.data
  if (!d.status && !d.enabled) return null
  const rows = [
    ['When', d.timeframe, 'timeframe'], ['Budget', d.budget, 'budget'], ['Area', d.area, 'area'],
  ] as const
  return (
    <Card title="AI texter">
      {!d.status ? (
        <p className="text-sm text-muted">Not started. If this lead came from a form, quiz, ad or the API, the texter asks its questions once they reply by SMS, WhatsApp or Telegram.</p>
      ) : (
        <div className="space-y-3 text-sm">
          <p className="flex flex-wrap items-center gap-2">
            <Chip tone={qualifyTone[d.status]}>{qualifyLabel[d.status]}</Chip>
            {d.at && <span className="text-muted">{formatDateTime(d.at)}</span>}
          </p>
          {d.reason && <p className="text-warn">{d.reason}</p>}
          <dl className="grid grid-cols-[6rem_1fr] gap-y-1">
            {rows.map(([label, value, key]) => (
              <div key={key} className="contents">
                <dt className="text-muted">{label}</dt>
                <dd className="font-medium">{value ?? (d.status === 'Asking' && d.asking === key ? <span className="font-normal text-muted">asked, waiting for the answer</span> : <span className="font-normal text-muted">—</span>)}</dd>
              </div>
            ))}
          </dl>
        </div>
      )}
    </Card>
  )
}
