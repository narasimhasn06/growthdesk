import { useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { emptyContact, ws, type ContactBody, type ContactDetail, type ContactRow, type Page, type TagCount, type WorkspaceInfo } from '../lib/crm'
import { formatPhone } from '../lib/format'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { ContactForm } from '../components/ContactForm'
import { Button, Card, Chip, EmptyState, ErrorNote, LinkButton, PageHeader, SkeletonRows, fieldClass } from '../components/ui'
import { TemperatureChip } from '../components/Score'

const PAGE_SIZE = 25

export default function ContactsPage() {
  return <WorkspaceGate>{info => <Contacts key={info.slug} info={info} />}</WorkspaceGate>
}

function Contacts({ info }: { info: WorkspaceInfo }) {
  const [search, setSearch] = useState('')
  const [tag, setTag] = useState('')
  const [temperature, setTemperature] = useState('')
  const [optedOut, setOptedOut] = useState('')
  const [page, setPage] = useState(1)
  const [adding, setAdding] = useState(false)
  const q = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) })
  if (search.trim()) q.set('search', search.trim())
  if (tag) q.set('tag', tag)
  if (temperature) q.set('temperature', temperature)
  if (optedOut) q.set('optedOut', optedOut)
  const tags = useQuery({ queryKey: ['tags', info.slug], queryFn: () => api<TagCount[]>(ws(info.slug, '/tags')) })
  const list = useQuery({
    queryKey: ['contacts', info.slug, search.trim(), tag, temperature, optedOut, page, PAGE_SIZE],
    queryFn: () => api<Page<ContactRow>>(ws(info.slug, `/contacts?${q}`)),
    placeholderData: prev => prev,
  })
  const pages = list.data ? Math.max(1, Math.ceil(list.data.total / PAGE_SIZE)) : 1

  return (
    <section className="max-w-5xl space-y-4">
      <PageHeader title="Contacts" subtitle={info.myRole === 'Seat' ? 'Contacts you own or have a lead for' : info.name}
        actions={
          <span className="flex flex-wrap gap-2">
            {info.canManage && <LinkButton to="/import">Import CSV</LinkButton>}
            {info.canEdit && <Button onClick={() => setAdding(a => !a)}>{adding ? 'Close' : 'Add contact'}</Button>}
          </span>
        } />
      {adding && <AddContact info={info} />}
      <div className="flex flex-wrap gap-2">
        <input type="search" aria-label="Search contacts" placeholder="Search name, email, phone or company"
          className={`${fieldClass} max-w-md`} value={search} onChange={e => { setSearch(e.target.value); setPage(1) }} />
        <select aria-label="Filter by tag" className={`${fieldClass} !w-auto`} value={tag} onChange={e => { setTag(e.target.value); setPage(1) }}>
          <option value="">All tags</option>
          {tags.data?.map(t => <option key={t.tag} value={t.tag}>{t.tag} ({t.contacts})</option>)}
        </select>
        <select aria-label="Filter by temperature" className={`${fieldClass} !w-auto`} value={temperature} onChange={e => { setTemperature(e.target.value); setPage(1) }}>
          <option value="">Any temperature</option>
          <option value="Hot">Hot</option>
          <option value="Warm">Warm</option>
          <option value="Cool">Cool</option>
        </select>
        <select aria-label="Filter by opt-out" className={`${fieldClass} !w-auto`} value={optedOut} onChange={e => { setOptedOut(e.target.value); setPage(1) }}>
          <option value="">Opted out or not</option>
          <option value="true">Opted out</option>
          <option value="false">Not opted out</option>
        </select>
      </div>
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {list.isLoading && <SkeletonRows rows={5} />}
      {list.data && list.data.total === 0 && (
        <EmptyState title={search || tag || temperature || optedOut ? 'No contacts match' : 'No contacts yet'}
          hint={search || tag || temperature || optedOut ? 'Try part of a name, the email domain or another filter.' : undefined} />
      )}
      {list.data && list.data.total > 0 && (
        <Card>
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="text-left text-label text-muted">
                <tr><th className="py-2 pr-3">Name</th><th className="py-2 pr-3">Email</th><th className="py-2 pr-3">Phone</th>
                  <th className="py-2 pr-3">Tags</th><th className="py-2 pr-3">Lead</th><th className="py-2 pr-3 text-right">Open leads</th></tr>
              </thead>
              <tbody>
                {list.data.items.map(c => (
                  <tr key={c.id} className="border-t border-line">
                    <td className="py-2 pr-3"><Link to={`/contacts/${c.id}`} className="font-medium hover:text-brand">{c.name}</Link>
                      {c.company && <span className="block text-label text-muted">{c.company}</span>}</td>
                    <td className="py-2 pr-3 text-muted">{c.email ?? '—'}</td>
                    <td className="whitespace-nowrap py-2 pr-3 text-muted">{formatPhone(c.phone)}</td>
                    <td className="py-2 pr-3"><span className="flex flex-wrap gap-1">{c.tags.map(t => (
                      <button key={t} type="button" onClick={() => { setTag(t); setPage(1) }} aria-label={`Show contacts tagged ${t}`}><Chip>{t}</Chip></button>
                    ))}</span></td>
                    <td className="py-2 pr-3"><span className="flex flex-wrap gap-1">
                      <TemperatureChip temperature={c.temperature} />
                      {c.optedOut && <Chip tone="bad">Opted out</Chip>}
                    </span></td>
                    <td className="py-2 pr-3 text-right">{c.openLeads}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="mt-3 flex items-center justify-between text-sm text-muted">
            <span>{list.data.total} contact{list.data.total === 1 ? '' : 's'}</span>
            {pages > 1 && (
              <span className="flex items-center gap-2">
                <Button variant="quiet" disabled={page <= 1} onClick={() => setPage(p => p - 1)}>Previous</Button>
                Page {page} of {pages}
                <Button variant="quiet" disabled={page >= pages} onClick={() => setPage(p => p + 1)}>Next</Button>
              </span>
            )}
          </div>
        </Card>
      )}
    </section>
  )
}

function AddContact({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const navigate = useNavigate()
  const save = useMutation({
    mutationFn: (body: ContactBody) => apiPost<ContactDetail>(ws(info.slug, '/contacts'), body),
    onSuccess: c => {
      qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
      qc.invalidateQueries({ queryKey: ['workspaces'] })
      navigate(`/contacts/${c.id}`)
    },
  })
  return (
    <Card title="New contact">
      <ContactForm initial={{ ...emptyContact, source: 'Manual' }} saving={save.isPending} error={save.error as ApiError | null}
        submitLabel="Add contact" onSubmit={b => save.mutate(b)} />
    </Card>
  )
}
