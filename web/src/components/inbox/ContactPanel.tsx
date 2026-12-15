import type { ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../../lib/api'
import {
  channelLabel, consentTone, hourLabel, money, verdictTone, ws,
  type ConsentView, type LeadDetail, type Pipeline, type WorkspaceInfo,
} from '../../lib/crm'
import { formatPhone } from '../../lib/format'
import { urgencyTone, type ConversationView } from '../../lib/inbox'
import { TemperatureChip } from '../Score'
import { Chip, ErrorNote, Skeleton, fieldClass } from '../ui'

const kindTone = { Open: 'info', Won: 'ok', Lost: 'bad' } as const

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="space-y-2 border-b border-line px-4 py-3 last:border-b-0">
      <h3 className="text-label font-semibold uppercase tracking-wide text-muted">{title}</h3>
      {children}
    </section>
  )
}

/** Day 7: who this is, where their lead stands (stage and score) and what each channel's consent allows. */
export function ContactPanel({ info, view, onOpen }: {
  info: WorkspaceInfo; view: ConversationView; onOpen: (path: string) => void
}) {
  const { contact: c, conversation: row } = view
  return (
    <div className="text-sm">
      <Section title="Contact">
        <p className="text-base font-semibold">{c.name}</p>
        {c.company && <p className="text-muted">{c.company}</p>}
        <dl className="space-y-1">
          <div className="flex gap-2"><dt className="w-16 shrink-0 text-muted">Email</dt><dd className="min-w-0 break-all">{c.email ?? '—'}</dd></div>
          <div className="flex gap-2"><dt className="w-16 shrink-0 text-muted">Phone</dt><dd>{formatPhone(c.phone)}</dd></div>
          <div className="flex gap-2"><dt className="w-16 shrink-0 text-muted">Telegram</dt><dd>{c.telegramLinked ? 'Linked' : 'Not linked'}</dd></div>
          <div className="flex gap-2"><dt className="w-16 shrink-0 text-muted">Source</dt><dd>{c.source}</dd></div>
        </dl>
        {c.tags.length > 0 && <div className="flex flex-wrap gap-1">{c.tags.map(t => <Chip key={t}>{t}</Chip>)}</div>}
        <div className="flex flex-wrap items-center gap-2">
          <Chip tone={urgencyTone[row.urgency]}>{row.urgency} urgency</Chip>
          <span className="text-label text-muted">{row.urgencyReason}</span>
        </div>
        <button type="button" onClick={() => onOpen(`/contacts/${c.id}`)} className="font-medium text-brand hover:underline">Open contact</button>
      </Section>
      <LeadSection info={info} leadId={row.leadId} onOpen={onOpen} />
      <ConsentSection info={info} contactId={c.id} onOpen={onOpen} />
    </div>
  )
}

function LeadSection({ info, leadId, onOpen }: { info: WorkspaceInfo; leadId: string | null; onOpen: (path: string) => void }) {
  const qc = useQueryClient()
  const key = ['lead', info.slug, leadId]
  const lead = useQuery({ queryKey: key, queryFn: () => api<LeadDetail>(ws(info.slug, `/leads/${leadId}`)), enabled: !!leadId })
  const pipelines = useQuery({
    queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')), enabled: !!leadId && info.canEdit,
  })
  const move = useMutation({
    mutationFn: (stageId: string) => apiPost<LeadDetail>(ws(info.slug, `/leads/${leadId}/move`), { stageId }),
    onSuccess: data => {
      qc.setQueryData(key, data)
      qc.invalidateQueries({ queryKey: ['leads', info.slug] })
      qc.invalidateQueries({ queryKey: ['inbox'] })
      qc.invalidateQueries({ queryKey: ['conversation', info.slug] })
    },
  })

  if (!leadId) return <Section title="Lead"><p className="text-muted">No lead yet. Add one from the pipeline when they are a real prospect.</p></Section>
  if (lead.isLoading) return <Section title="Lead"><Skeleton className="h-16 w-full" /></Section>
  if (lead.error) return <Section title="Lead"><ErrorNote message={(lead.error as Error).message} /></Section>
  const l = lead.data!.lead
  const pipeline = pipelines.data?.find(p => p.id === l.pipelineId)
  const err = move.error as ApiError | null
  return (
    <Section title="Lead">
      <button type="button" onClick={() => onOpen(`/leads/${l.id}`)} className="text-left font-medium hover:text-brand">{l.title}</button>
      <div className="flex flex-wrap items-center gap-2">
        <Chip tone={kindTone[l.stageKind]}>{l.stageName}</Chip>
        {l.stageKind === 'Open' && <TemperatureChip temperature={l.temperature} score={l.score} />}
        <span className="text-muted">{money(l.value, info.currency)}</span>
      </div>
      {l.scoreReason && <p className="text-label text-muted">{l.scoreReason}</p>}
      <p className="text-label text-muted">Assigned to {l.assignedName ?? 'nobody'}</p>
      {info.canEdit && pipeline && (
        <label className="block">
          <span className="mb-1 block text-label text-muted">Move to stage</span>
          <select className={fieldClass} value={l.stageId} disabled={move.isPending} onChange={e => move.mutate(e.target.value)}>
            {[...pipeline.stages].sort((a, b) => a.position - b.position).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
      )}
      {err && <ErrorNote message={err.message} details={err.details} />}
    </Section>
  )
}

function ConsentSection({ info, contactId, onOpen }: { info: WorkspaceInfo; contactId: string; onOpen: (path: string) => void }) {
  const view = useQuery({
    queryKey: ['consent', info.slug, contactId], queryFn: () => api<ConsentView>(ws(info.slug, `/contacts/${contactId}/consent`)),
    refetchInterval: 30_000,
  })
  if (view.isLoading) return <Section title="Consent"><Skeleton className="h-24 w-full" /></Section>
  if (view.error) return <Section title="Consent"><ErrorNote message={(view.error as Error).message} /></Section>
  const v = view.data!
  return (
    <Section title="Consent">
      {v.optedOut && <Chip tone="bad">Opted out: no messages on any channel</Chip>}
      <p className="text-label text-muted">
        Their time {v.localTime.replace('T', ' ').slice(11, 16)} ({v.timeZone}) · texting {hourLabel(v.textingStartHour)}–{hourLabel(v.textingEndHour)}
      </p>
      <ul className="space-y-1.5">
        {v.channels.map(ch => (
          <li key={ch.channel} className="flex flex-wrap items-center gap-1.5" title={ch.sendReason}>
            <span className="w-20 shrink-0 font-medium">{channelLabel[ch.channel]}</span>
            <Chip tone={consentTone[ch.status]}>{ch.status === 'None' ? 'No consent' : ch.status}</Chip>
            <Chip tone={verdictTone[ch.sendNow]}>{ch.sendNow}</Chip>
          </li>
        ))}
      </ul>
      <p className="text-label text-muted">Replies to someone who wrote in the last 24 hours need no consent record; an opt-out always wins.</p>
      <button type="button" onClick={() => onOpen(`/contacts/${contactId}`)} className="font-medium text-brand hover:underline">Manage consent</button>
    </Section>
  )
}
