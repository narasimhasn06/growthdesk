import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { money, ws, type ContactRow, type LeadRow, type Page, type Pipeline, type WorkspaceInfo } from '../lib/crm'
import { formatDate } from '../lib/format'
import { WorkspaceGate, Field } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'
import { TemperatureChip } from '../components/Score'

export default function PipelinePage() {
  return <WorkspaceGate>{info => <Board key={info.slug} info={info} />}</WorkspaceGate>
}

const kindTone = { Open: 'neutral', Won: 'ok', Lost: 'bad' } as const

function Board({ info }: { info: WorkspaceInfo }) {
  const pipelines = useQuery({ queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')) })
  const [pipelineId, setPipelineId] = useState<string | null>(null)
  const [assigned, setAssigned] = useState('')
  const [temperature, setTemperature] = useState('')
  const [adding, setAdding] = useState(false)
  const pipeline = pipelines.data?.find(p => p.id === pipelineId) ?? pipelines.data?.[0]

  const params = new URLSearchParams()
  if (pipeline) params.set('pipelineId', pipeline.id)
  if (assigned) params.set('assigned', assigned)
  if (temperature) params.set('temperature', temperature)
  const leads = useQuery({
    queryKey: ['leads', info.slug, pipeline?.id, assigned, temperature],
    queryFn: () => api<LeadRow[]>(ws(info.slug, `/leads?${params}`)),
    enabled: !!pipeline,
  })

  return (
    <section className="space-y-4">
      <PageHeader title={`${info.name} pipeline`}
        subtitle={info.myRole === 'Seat' ? 'Your assigned leads' : 'Every open lead, plus those closed in the last 30 days'}
        actions={info.canEdit && pipeline && <Button onClick={() => setAdding(a => !a)}>{adding ? 'Close' : 'New lead'}</Button>} />

      {pipelines.error && <ErrorNote message={(pipelines.error as Error).message} />}
      {pipelines.isLoading && <SkeletonRows rows={3} />}

      {pipelines.data && (
        <div className="flex flex-wrap items-center gap-2">
          <div role="tablist" aria-label="Pipelines" className="flex flex-wrap gap-1 rounded-lg bg-sunken p-1">
            {pipelines.data.map(p => (
              <button key={p.id} role="tab" aria-selected={p.id === pipeline?.id} onClick={() => setPipelineId(p.id)}
                className={`rounded-md px-3 py-1.5 text-sm font-medium ${p.id === pipeline?.id ? 'bg-surface shadow-sm' : 'text-muted hover:text-ink'}`}>
                {p.name}
              </button>
            ))}
          </div>
          {info.myRole !== 'Seat' && (
            <select aria-label="Assigned to" value={assigned} onChange={e => setAssigned(e.target.value)}
              className="rounded-lg border border-line bg-surface px-2 py-1.5 text-sm">
              <option value="">Everyone</option>
              {info.memberId && <option value="me">Assigned to me</option>}
              <option value="unassigned">Unassigned</option>
            </select>
          )}
          <select aria-label="Temperature" value={temperature} onChange={e => setTemperature(e.target.value)}
            className="rounded-lg border border-line bg-surface px-2 py-1.5 text-sm">
            <option value="">Hot, warm and cool</option>
            <option value="Hot">Hot only</option>
            <option value="Warm">Warm only</option>
            <option value="Cool">Cool only</option>
          </select>
        </div>
      )}

      {adding && pipeline && <NewLead info={info} pipeline={pipeline} onDone={() => setAdding(false)} />}
      {leads.error && <ErrorNote message={(leads.error as Error).message} />}
      {pipeline && leads.isLoading && <SkeletonRows rows={3} />}
      {pipeline && leads.data && (
        leads.data.length === 0 && info.myRole === 'Seat'
          ? <EmptyState title="No leads assigned to you here" hint="A manager assigns leads; new ones you create are yours." />
          : (
            <div className="-mx-4 overflow-x-auto px-4 pb-2 md:mx-0 md:px-0">
              <div className="flex min-w-max gap-3">
                {[...pipeline.stages].sort((a, b) => a.position - b.position).map(stage => {
                  const inStage = leads.data.filter(l => l.stageId === stage.id)
                  const total = inStage.reduce((sum, l) => sum + (l.value ?? 0), 0)
                  return (
                    <div key={stage.id} className="w-64 shrink-0 rounded-card bg-sunken p-2">
                      <div className="mb-2 flex items-center justify-between gap-2 px-1">
                        <h2 className="text-sm font-semibold">{stage.name}</h2>
                        <Chip tone={kindTone[stage.kind]}>{inStage.length}</Chip>
                      </div>
                      {total > 0 && <p className="mb-2 px-1 text-label text-muted">{money(total, info.currency)}</p>}
                      <ul className="space-y-2">
                        {inStage.map(l => <LeadCard key={l.id} lead={l} pipeline={pipeline} info={info} />)}
                      </ul>
                    </div>
                  )
                })}
              </div>
            </div>
          )
      )}
    </section>
  )
}

function LeadCard({ lead, pipeline, info }: { lead: LeadRow; pipeline: Pipeline; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const move = useMutation({
    mutationFn: (stageId: string) => apiPost(ws(info.slug, `/leads/${lead.id}/move`), { stageId }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['leads', info.slug] })
      qc.invalidateQueries({ queryKey: ['workspaces'] })
    },
  })
  return (
    <li className="rounded-lg border border-line bg-surface p-3 shadow-sm">
      <Link to={`/leads/${lead.id}`} className="block text-sm font-medium hover:text-brand">{lead.title}</Link>
      <Link to={`/contacts/${lead.contactId}`} className="block text-label text-muted hover:text-brand">{lead.contactName}</Link>
      {lead.stageKind === 'Open' && lead.scoreReason && <p className="mt-1 line-clamp-2 text-label text-muted" title={lead.scoreReason}>{lead.scoreReason}</p>}
      <div className="mt-2 flex flex-wrap items-center gap-2 text-label">
        {lead.stageKind === 'Open' && <TemperatureChip temperature={lead.temperature} score={lead.score} />}
        {lead.value != null && <span className="font-medium">{money(lead.value, info.currency)}</span>}
        <span className="text-muted">{lead.assignedName ?? 'Unassigned'}</span>
        <span className="text-muted">· {formatDate(lead.stageChangedAt)}</span>
      </div>
      {info.canEdit && (
        <select aria-label={`Move ${lead.title}`} value={lead.stageId} disabled={move.isPending}
          onChange={e => move.mutate(e.target.value)}
          className="mt-2 w-full rounded-md border border-line bg-surface px-2 py-1 text-label">
          {[...pipeline.stages].sort((a, b) => a.position - b.position).map(s => <option key={s.id} value={s.id}>Move to: {s.name}</option>)}
        </select>
      )}
      {move.error && <p role="alert" className="mt-1 text-label text-bad">{(move.error as Error).message}</p>}
    </li>
  )
}

function NewLead({ info, pipeline, onDone }: { info: WorkspaceInfo; pipeline: Pipeline; onDone: () => void }) {
  const qc = useQueryClient()
  const contacts = useQuery({
    queryKey: ['contacts', info.slug, '', 1, 100],
    queryFn: () => api<Page<ContactRow>>(ws(info.slug, '/contacts?pageSize=100')),
  })
  const [contactId, setContactId] = useState('')
  const [title, setTitle] = useState('')
  const [value, setValue] = useState('')
  const save = useMutation({
    mutationFn: () => apiPost<LeadRow>(ws(info.slug, '/leads'), {
      contactId, pipelineId: pipeline.id, title, value: value === '' ? null : Number(value),
    }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['leads', info.slug] })
      qc.invalidateQueries({ queryKey: ['workspaces'] })
      onDone()
    },
  })
  const error = save.error as ApiError | null
  return (
    <Card title={`New lead in ${pipeline.name}`}>
      <form className="grid gap-3 md:grid-cols-4" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <Field label="Contact" hint={contacts.data?.items.length === 0 ? 'Add a contact first.' : undefined}>
          <select required className={fieldClass} value={contactId} onChange={e => setContactId(e.target.value)}>
            <option value="">Choose…</option>
            {contacts.data?.items.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        </Field>
        <Field label="Title"><input required maxLength={160} className={fieldClass} value={title} onChange={e => setTitle(e.target.value)} /></Field>
        <Field label={`Value (${info.currency})`}><input type="number" min={0} className={fieldClass} value={value} onChange={e => setValue(e.target.value)} /></Field>
        <div className="flex items-end"><Button type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Add lead'}</Button></div>
      </form>
      {info.myRole === 'Seat' && <p className="mt-2 text-label text-muted">New leads you add are assigned to you.</p>}
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
    </Card>
  )
}
