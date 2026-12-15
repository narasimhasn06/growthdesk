import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiSend, type ApiError } from '../lib/api'
import { money, ws, type ContactBody, type ContactDetail, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatPhone } from '../lib/format'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { ContactForm } from '../components/ContactForm'
import { ConsentCard } from '../components/ConsentCard'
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
  const contact = useQuery({ queryKey: ['contact', info.slug, id], queryFn: () => api<ContactDetail>(ws(info.slug, `/contacts/${id}`)) })
  const save = useMutation({
    mutationFn: (body: ContactBody) => apiSend<ContactDetail>('PUT', ws(info.slug, `/contacts/${id}`), body),
    onSuccess: data => {
      qc.setQueryData(['contact', info.slug, id], data)
      qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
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
        actions={info.canEdit && !editing && <Button variant="quiet" onClick={() => setEditing(true)}>Edit</Button>} />
      {c.optedOut && <Chip tone="bad">Opted out: no messages on any channel</Chip>}
      <Card title="Details">
        {editing ? (
          <ContactForm
            initial={{ firstName: c.firstName, lastName: c.lastName, email: c.email ?? '', phone: c.phone ?? '',
              company: c.company ?? '', source: c.source, tags: c.tags }}
            saving={save.isPending} error={save.error as ApiError | null} submitLabel="Save changes"
            onSubmit={b => save.mutate(b)} onCancel={() => { save.reset(); setEditing(false) }} />
        ) : (
          <dl className="grid gap-3 text-sm sm:grid-cols-2">
            <div><dt className="text-label text-muted">Email</dt><dd>{c.email ?? '—'}</dd></div>
            <div><dt className="text-label text-muted">Phone</dt><dd>{formatPhone(c.phone)}</dd></div>
            <div><dt className="text-label text-muted">Source</dt><dd>{c.source}</dd></div>
            <div><dt className="text-label text-muted">Added</dt><dd>{formatDate(c.createdAt)}</dd></div>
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
      <ConsentCard info={info} contactId={c.id} hasEmail={!!c.email} hasPhone={!!c.phone} />
    </section>
  )
}
