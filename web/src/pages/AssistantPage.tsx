import { useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { dayKey, dayLabel, hourLabel, timeLabel } from '../lib/bookings'
import {
  beforeLabel, briefingStatus, reminderChip, reminderChoices, timeValue,
  type AgendaRow, type AssistantSettings, type AssistantView, type Briefing, type EventBody,
} from '../lib/assistant'
import { FinanceCard, VoiceCard } from '../components/AssistantOwner'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function AssistantPage() {
  return <WorkspaceGate>{info => <Assistant key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 31: the morning briefing, and the team's diary with a reminder before every event. */
function Assistant({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({
    queryKey: ['assistant', info.slug], queryFn: () => api<AssistantView>(ws(info.slug, '/assistant')), refetchInterval: 30_000,
  })
  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title="Assistant" subtitle={`A briefing every morning and a reminder before every event, for the team · times in ${info.timeZone}`} />
      {q.isLoading && <SkeletonRows rows={5} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && (
        <>
          <Settings s={q.data.settings} info={info} />
          <Agenda v={q.data} info={info} />
          <Now v={q.data} info={info} />
          {q.data.last && <Last b={q.data.last} />}
          {info.canManage && <><FinanceCard info={info} /><VoiceCard info={info} /></>}
        </>
      )}
    </section>
  )
}

function Settings({ s, info }: { s: AssistantSettings; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const save = useMutation({
    mutationFn: (body: Partial<AssistantSettings>) => apiSend<AssistantSettings>('PUT', ws(info.slug, '/assistant/settings'), body),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['assistant', info.slug] }),
  })
  const send = useMutation({
    mutationFn: () => apiPost<Briefing>(ws(info.slug, '/assistant/send')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['assistant', info.slug] }),
  })
  const error = (save.error ?? send.error) as ApiError | null
  const select = 'rounded-lg border border-line bg-surface px-2 py-1'
  return (
    <Card title="When it writes to the team">
      <div className="space-y-3 text-sm">
        {info.canManage ? (
          <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
            <span className="flex items-center gap-2">
              <label className="flex items-center gap-1.5">
                <input type="checkbox" className="size-4 accent-brand" checked={s.briefingEnabled} disabled={save.isPending}
                  onChange={e => save.mutate({ briefingEnabled: e.target.checked })} />
                Morning briefing at
              </label>
              <select aria-label="Briefing hour" className={select} value={s.briefingHour} disabled={save.isPending}
                onChange={e => save.mutate({ briefingHour: Number(e.target.value) })}>
                {[5, 6, 7, 8, 9, 10, 11, 12].map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
              </select>
            </span>
            <span className="flex items-center gap-2">
              <label className="flex items-center gap-1.5">
                <input type="checkbox" className="size-4 accent-brand" checked={s.remindersEnabled} disabled={save.isPending}
                  onChange={e => save.mutate({ remindersEnabled: e.target.checked })} />
                Event reminders
              </label>
              <select aria-label="Remind" className={select} value={s.reminderMinutes} disabled={save.isPending}
                onChange={e => save.mutate({ reminderMinutes: Number(e.target.value) })}>
                {reminderChoices.map(m => <option key={m} value={m}>{beforeLabel(m)}</option>)}
              </select>
            </span>
            <Button variant="quiet" className="ml-auto" disabled={send.isPending} onClick={() => send.mutate()}>
              {send.isPending ? 'Sending…' : 'Send briefing now'}
            </Button>
          </div>
        ) : (
          <div className="flex flex-wrap gap-2">
            <Chip tone={s.briefingEnabled ? 'ok' : 'neutral'}>{s.briefingEnabled ? `Morning briefing at ${hourLabel(s.briefingHour)}` : 'Morning briefing off'}</Chip>
            <Chip tone={s.remindersEnabled ? 'ok' : 'neutral'}>{s.remindersEnabled ? `Reminders ${beforeLabel(s.reminderMinutes)}` : 'Reminders off'}</Chip>
          </div>
        )}
        {send.data && (
          <p role="status" className={send.data.status === 'Sent' ? 'text-ok' : 'text-bad'}>{briefingStatus[send.data.status].label}. {send.data.result}</p>
        )}
        {error && <ErrorNote message={error.message} details={error.details} />}
        <p className="text-label text-muted">
          They go to the team's Telegram and Slack and to the alert recipients in <Link to="/settings" className="font-medium text-brand hover:underline">Settings</Link>, never
          to a customer.
        </p>
      </div>
    </Card>
  )
}

function Agenda({ v, info }: { v: AssistantView; info: WorkspaceInfo }) {
  const [adding, setAdding] = useState(false)
  const tz = info.timeZone
  const days = [...new Set(v.agenda.map(a => dayKey(new Date(a.startsAt), tz)))]
  const today = v.now.day
  return (
    <Card title={`Coming events, next ${v.agendaDays} days`}>
      <div className="space-y-4 text-sm">
        {info.canEdit && !adding && <Button onClick={() => setAdding(true)}>Add an event</Button>}
        {adding && <EventForm info={info} today={today} onDone={() => setAdding(false)} />}
        {v.agenda.length === 0 && <EmptyState title="Nothing coming up" hint="Customer bookings appear here by themselves. Add the team's own meetings and deadlines." />}
        {days.map(d => (
          <div key={d}>
            <h3 className="font-semibold">{dayLabel(d)}{d === today && ' · today'}</h3>
            <ul className="divide-y divide-line">
              {v.agenda.filter(a => dayKey(new Date(a.startsAt), tz) === d).map(a => <AgendaItem key={a.id} a={a} info={info} today={today} />)}
            </ul>
          </div>
        ))}
      </div>
    </Card>
  )
}

function AgendaItem({ a, info, today }: { a: AgendaRow; info: WorkspaceInfo; today: string }) {
  const qc = useQueryClient()
  const [mode, setMode] = useState<'show' | 'edit' | 'delete'>('show')
  const remove = useMutation({
    mutationFn: () => apiDelete(ws(info.slug, `/events/${a.id}`)),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['assistant', info.slug] }),
  })
  const chip = reminderChip[a.reminder]
  if (mode === 'edit') return <li className="py-3"><EventForm info={info} today={today} event={a} onDone={() => setMode('show')} /></li>
  return (
    <li className="flex flex-wrap items-start gap-3 py-2.5">
      <span className="w-20 shrink-0 font-medium tabular-nums">{timeLabel(a.startsAt, info.timeZone)}</span>
      <div className="min-w-0 flex-1 basis-56 space-y-0.5 break-words">
        <p className="font-medium">
          {a.title}
          {a.contactId && <> · <Link to={`/contacts/${a.contactId}`} className="text-brand hover:underline">{a.who || 'Contact'}</Link></>}
        </p>
        <p className="text-label text-muted">{a.kind === 'booking' ? 'Booking' : 'Team event'} · {a.minutes} min{a.place && ` · ${a.place}`} · by {a.by}</p>
        {a.notes && <p className="whitespace-pre-line text-label text-muted">{a.notes}</p>}
        {remove.error && <ErrorNote message={(remove.error as Error).message} />}
      </div>
      <span title={a.reminderNote ?? undefined}><Chip tone={chip.tone}>{chip.label}{a.remindedAt && a.reminder === 'sent' ? ` ${timeLabel(a.remindedAt, info.timeZone)}` : ''}</Chip></span>
      {a.canChange && mode === 'show' && (
        <span className="flex gap-3">
          <button className="font-medium text-brand hover:underline" aria-label={`Change ${a.title}`} onClick={() => setMode('edit')}>Change</button>
          <button className="font-medium text-brand hover:underline" aria-label={`Delete ${a.title}`} onClick={() => setMode('delete')}>Delete</button>
        </span>
      )}
      {mode === 'delete' && (
        <span className="flex gap-2">
          <Button variant="danger" disabled={remove.isPending} onClick={() => remove.mutate()}>{remove.isPending ? 'Deleting…' : 'Yes, delete'}</Button>
          <Button variant="quiet" onClick={() => setMode('show')}>Keep</Button>
        </span>
      )}
    </li>
  )
}

function EventForm({ info, today, event, onDone }: { info: WorkspaceInfo; today: string; event?: AgendaRow; onDone: () => void }) {
  const qc = useQueryClient()
  const [f, setF] = useState<EventBody>(() => event
    ? {
        title: event.title, date: dayKey(new Date(event.startsAt), info.timeZone), time: timeValue(event.startsAt, info.timeZone),
        minutes: event.minutes, place: event.place ?? '', notes: event.notes ?? '',
      }
    : { title: '', date: today, time: '', minutes: 30, place: '', notes: '' })
  const set = (part: Partial<EventBody>) => setF(x => ({ ...x, ...part }))
  const save = useMutation({
    mutationFn: () => event
      ? apiSend<AgendaRow>('PUT', ws(info.slug, `/events/${event.id}`), f)
      : apiPost<AgendaRow>(ws(info.slug, '/events'), f),
    onSuccess: async () => { await qc.invalidateQueries({ queryKey: ['assistant', info.slug] }); onDone() },
  })
  const error = save.error as ApiError | null
  const submit = (e: FormEvent) => { e.preventDefault(); save.mutate() }
  return (
    <form onSubmit={submit} className="space-y-3 rounded-lg bg-sunken p-3" aria-label={event ? 'Change the event' : 'Add an event'}>
      <Field label="What"><input className={fieldClass} required maxLength={120} value={f.title} onChange={e => set({ title: e.target.value })} /></Field>
      <div className="grid gap-3 sm:grid-cols-3">
        <Field label="Day"><input type="date" className={fieldClass} required min={today} value={f.date} onChange={e => set({ date: e.target.value })} /></Field>
        <Field label="Starts at" hint={info.timeZone}><input type="time" className={fieldClass} required value={f.time} onChange={e => set({ time: e.target.value })} /></Field>
        <Field label="Minutes"><input type="number" className={fieldClass} required min={5} max={1440} value={f.minutes || ''} onChange={e => set({ minutes: Number(e.target.value) })} /></Field>
      </div>
      <Field label="Place (optional)" hint="An address or a meeting link"><input className={fieldClass} maxLength={200} value={f.place} onChange={e => set({ place: e.target.value })} /></Field>
      <Field label="Notes (optional)"><textarea className={`${fieldClass} min-h-16`} maxLength={500} value={f.notes} onChange={e => set({ notes: e.target.value })} /></Field>
      {error && <ErrorNote message={error.message} details={error.details} />}
      <div className="flex gap-2">
        <Button type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button>
        <Button type="button" variant="quiet" onClick={onDone}>Cancel</Button>
      </div>
    </form>
  )
}

function Now({ v, info }: { v: AssistantView; info: WorkspaceInfo }) {
  return (
    <Card title="The briefing as it stands now">
      <p className="mb-4 text-sm">{v.now.opening}</p>
      <div className="grid gap-4 text-sm sm:grid-cols-2">
        {v.now.sections.map(s => (
          <div key={s.title}>
            <h3 className="font-semibold">
              {s.path === '/assistant' ? s.title : <Link to={s.path} className="text-brand hover:underline">{s.title}</Link>}
            </h3>
            <ul className="mt-1 list-disc space-y-0.5 pl-5 text-muted">{s.lines.map((l, i) => <li key={i}>{l}</li>)}</ul>
          </div>
        ))}
      </div>
      <p className="mt-4 text-label text-muted">
        {info.myRole === 'Seat' ? 'Your own contacts only. ' : ''}In the one that is sent, the AI writes the opening lines. It sees these counts, no names and no messages.
      </p>
    </Card>
  )
}

function Last({ b }: { b: Briefing }) {
  const [open, setOpen] = useState(false)
  const status = briefingStatus[b.status]
  return (
    <Card title="The last briefing">
      <div className="space-y-3 text-sm">
        <p className="flex flex-wrap items-center gap-2">
          <Chip tone={status.tone}>{status.label}</Chip>
          <span>{dayLabel(b.day)}</span>
          <span className="text-muted">{formatDateTime(b.sentAt ?? b.claimedAt)} your time · {b.by === 'Schedule' ? 'by itself' : `by ${b.by}`}{b.attempts > 1 && ` · try ${b.attempts}`}</span>
        </p>
        {b.opening && <p>{b.opening}</p>}
        {b.writtenBy && <p className="text-label text-muted">Opening lines by {b.writtenBy === 'ai' ? 'AI' : 'rules'}{b.note && `: ${b.note}`}{b.result && ` · ${b.result}`}</p>}
        {b.body && <button className="font-medium text-brand hover:underline" onClick={() => setOpen(o => !o)}>{open ? 'Hide the email' : 'Show the email'}</button>}
        {open && <pre className="overflow-x-auto whitespace-pre-wrap break-words rounded-lg bg-sunken p-3 font-sans text-label">{b.body}</pre>}
      </div>
    </Card>
  )
}
