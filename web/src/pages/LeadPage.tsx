import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { money, ws, type LeadDetail, type Member, type Pipeline, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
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
