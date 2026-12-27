import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { money, ws, type ContactBody, type ContactDetail, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime, formatPhone } from '../lib/format'
import { enrollmentTone, type EnrollmentRow } from '../lib/journeys'
import { callLength, type CallRow } from '../lib/calls'
import { VOICE_BY, dayKey, dayLabel, textLabel, timeLabel, type BookingRow } from '../lib/bookings'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { ContactForm } from '../components/ContactForm'
import { ConsentCard } from '../components/ConsentCard'
import { NotesCard } from '../components/NotesCard'
import { TemperatureChip } from '../components/Score'
import { Button, Card, Chip, EmptyState, ErrorNote, LinkButton, PageHeader, SkeletonRows } from '../components/ui'

export default function ContactPage() {
  return <WorkspaceGate>{info => <Contact key={info.slug} info={info} />}</WorkspaceGate>
}

const kindTone = { Open: 'info', Won: 'ok', Lost: 'bad' } as const

function Contact({ info }: { info: WorkspaceInfo }) {
  const { id = '' } = useParams()
  const qc = useQueryClient()
  const [editing, setEditing] = useState(false)
  const navigate = useNavigate()
  // Day 9: opens (or starts) this contact's conversation in the inbox
  const message = useMutation({
    mutationFn: () => apiPost<{ conversationId: string }>(ws(info.slug, `/contacts/${id}/conversation`)),
    onSuccess: r => navigate(`/inbox/${info.slug}/${r.conversationId}`),
  })
  const contact = useQuery({ queryKey: ['contact', info.slug, id], queryFn: () => api<ContactDetail>(ws(info.slug, `/contacts/${id}`)) })
  const save = useMutation({
    mutationFn: (body: ContactBody) => apiSend<ContactDetail>('PUT', ws(info.slug, `/contacts/${id}`), body),
    onSuccess: data => {
      qc.setQueryData(['contact', info.slug, id], data)
      qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
      qc.invalidateQueries({ queryKey: ['consent', info.slug, id] })   // a new email or phone changes what can be sent
      setEditing(false)
    },
  })

  if (contact.isLoading) return <SkeletonRows rows={4} />
  if (contact.error) {
    const e = contact.error as ApiError
    return e.status === 404
      ? <EmptyState title="Contact not found" hint="It may belong to another workspace, or not be assigned to you." action={<LinkButton to="/contacts">Back to contacts</LinkButton>} />
      : <ErrorNote message={e.message} />
  }
  const c = contact.data!
  return (
    <section className="max-w-4xl space-y-4">
      <PageHeader title={`${c.firstName} ${c.lastName}`.trim()} subtitle={c.company ?? `Source: ${c.source}`}
        actions={info.canEdit && !editing && (
          <div className="flex gap-2">
            <Button disabled={message.isPending} onClick={() => message.mutate()}>Message</Button>
            <Button variant="quiet" onClick={() => setEditing(true)}>Edit</Button>
          </div>
        )} />
      {message.error && <ErrorNote message={(message.error as Error).message} />}
      {c.optedOut && <Chip tone="bad">Opted out: no messages on any channel</Chip>}
      <Card title="Details">
        {editing ? (
          <ContactForm
            initial={{ firstName: c.firstName, lastName: c.lastName, email: c.email ?? '', phone: c.phone ?? '',
              company: c.company ?? '', source: c.source, tags: c.tags, birthday: c.birthday ?? '' }}
            saving={save.isPending} error={save.error as ApiError | null} submitLabel="Save changes"
            onSubmit={b => save.mutate(b)} onCancel={() => { save.reset(); setEditing(false) }} />
        ) : (
          <dl className="grid gap-3 text-sm sm:grid-cols-2">
            <div><dt className="text-label text-muted">Email</dt><dd>{c.email ?? '—'}</dd></div>
            <div><dt className="text-label text-muted">Phone</dt><dd>{formatPhone(c.phone)}</dd></div>
            <div><dt className="text-label text-muted">Source</dt><dd>{c.source}</dd></div>
            <div><dt className="text-label text-muted">Added</dt><dd>{formatDate(c.createdAt)}</dd></div>
            {c.birthday && <div><dt className="text-label text-muted">Birthday</dt><dd>{new Date(`${c.birthday}T12:00:00`).toLocaleDateString('en-GB', { day: 'numeric', month: 'long' })}</dd></div>}
            <div className="sm:col-span-2"><dt className="text-label text-muted">Tags</dt>
              <dd className="mt-1 flex flex-wrap gap-1">{c.tags.length ? c.tags.map(t => <Chip key={t}>{t}</Chip>) : '—'}</dd></div>
          </dl>
        )}
      </Card>
      <Card title={`Leads (${c.leads.length})`}>
        {c.leads.length === 0 ? <p className="text-sm text-muted">No leads for this contact yet. Add one from the pipeline.</p> : (
          <ul className="divide-y divide-line">
            {c.leads.map(l => (
              <li key={l.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
                <Link to={`/leads/${l.id}`} className="font-medium hover:text-brand">{l.title}</Link>
                <span className="flex flex-wrap items-center gap-2">
                  {l.stageKind === 'Open' && <TemperatureChip temperature={l.temperature} score={l.score} />}
                  <Chip tone={kindTone[l.stageKind]}>{l.stageName}</Chip>
                  <span className="text-muted">{money(l.value, info.currency)}</span>
                  <span className="text-muted">{l.assignedName ?? 'Unassigned'}</span>
                </span>
              </li>
            ))}
          </ul>
        )}
      </Card>
      <NotesCard info={info} contactId={c.id} />
      <ConsentCard info={info} contactId={c.id} hasEmail={!!c.email} hasPhone={!!c.phone} />
      <ContactJourneys slug={info.slug} contactId={c.id} />
      <ContactBookings slug={info.slug} contactId={c.id} timeZone={info.timeZone} />
      <ContactCalls slug={info.slug} contactId={c.id} />
    </section>
  )
}

/** Day 9: the journeys this contact is in or has been through, and why each one ended. */
function ContactJourneys({ slug, contactId }: { slug: string; contactId: string }) {
  const q = useQuery({ queryKey: ['contact', slug, contactId, 'journeys'], queryFn: () => api<EnrollmentRow[]>(ws(slug, `/contacts/${contactId}/journeys`)) })
  return (
    <Card title="Journeys">
      {q.isLoading && <SkeletonRows rows={2} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data?.length === 0 && <p className="text-sm text-muted">Not in any journey. A new lead, a stage move or a birthday starts one. <Link to="/journeys" className="font-medium text-brand hover:underline">See journeys</Link></p>}
      {q.data && q.data.length > 0 && (
        <ul className="divide-y divide-line">
          {q.data.map(e => (
            <li key={e.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
              <span className="font-medium">{e.journey}</span>
              <span className="flex flex-wrap items-center gap-2 text-muted">
                <Chip tone={enrollmentTone[e.status]}>{e.status}</Chip>
                {e.status === 'Active' && e.nextAt
                  ? <span>step {e.nextStep + 1} of {e.steps} at {formatDateTime(e.nextAt)}</span>
                  : <span>{e.endReason}</span>}
              </span>
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}

/** Day 13: this contact's bookings, newest first. */
function ContactBookings({ slug, contactId, timeZone }: { slug: string; contactId: string; timeZone: string }) {
  const q = useQuery({ queryKey: ['bookings', slug, 'contact', contactId], queryFn: () => api<BookingRow[]>(ws(slug, `/contacts/${contactId}/bookings`)) })
  if (q.data?.length === 0) return null
  return (
    <Card title="Bookings">
      {q.isLoading && <SkeletonRows rows={2} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && q.data.length > 0 && (
        <ul className="divide-y divide-line">
          {q.data.map(b => (
            <li key={b.id} className="space-y-1 py-2 text-sm">
              <p className="flex flex-wrap items-center gap-2">
                <span className={`font-medium ${b.status === 'Cancelled' ? 'line-through' : ''}`}>
                  {b.title}, {dayLabel(dayKey(new Date(b.startsAt), timeZone))} at {timeLabel(b.startsAt, timeZone)}
                </span>
                {b.status === 'Cancelled' ? <Chip tone="warn">Cancelled</Chip> : <Chip tone="ok">Booked</Chip>}
                <Chip tone={b.by === VOICE_BY ? 'info' : 'neutral'}>{b.by}</Chip>
              </p>
              {b.notes && <p className="text-label text-muted">{b.notes}</p>}
              {b.status === 'Booked' && <p className="text-label text-muted">{textLabel(b.textStatus)}</p>}
            </li>
          ))}
        </ul>
      )}
      <p className="mt-2 text-sm"><Link to="/bookings" className="font-medium text-brand hover:underline">Open the diary</Link></p>
    </Card>
  )
}

/** Day 12: calls from this contact to the workspace's number, and what happened to the missed-call text. */
function ContactCalls({ slug, contactId }: { slug: string; contactId: string }) {
  const q = useQuery({ queryKey: ['contact', slug, contactId, 'calls'], queryFn: () => api<CallRow[]>(ws(slug, `/contacts/${contactId}/calls`)) })
  if (q.data?.length === 0) return null
  return (
    <Card title="Calls">
      {q.isLoading && <SkeletonRows rows={2} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && q.data.length > 0 && (
        <ul className="divide-y divide-line">
          {q.data.map(call => (
            <li key={call.id} className="space-y-1 py-2 text-sm">
              <p className="flex flex-wrap items-center gap-2">
                <Chip tone={call.outcome === 'Missed' ? 'warn' : 'ok'}>{call.outcome === 'Missed' ? 'Missed call' : call.agent ? `Answered by ${call.agent.toLowerCase()}` : 'Answered'}</Chip>
                <span className="text-muted">{formatDateTime(call.at)}</span>
                {call.reason && <span className="text-muted">· {call.reason}</span>}
                {call.durationSeconds != null && <span className="text-muted">· {callLength(call.durationSeconds)}</span>}
              </p>
              {call.textBack && <p className="text-label text-muted">Text-back: {call.textBack}</p>}
              {call.summary && <p className="text-muted">{call.summary}</p>}
              {call.actions && call.actions.length > 0 && (
                <ul className="list-disc pl-5 text-label text-muted">{call.actions.map(a => <li key={a}>{a}</li>)}</ul>
              )}
              {call.followUp && !call.followedUpAt && <p className="text-label"><Link to="/calls" className="font-medium text-brand hover:underline">Waiting for a call back</Link></p>}
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}
