import { useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, fieldClass, PageHeader, SkeletonRows } from '../components/ui'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { packKey, packsKey, type PackRow, type PackView } from '../lib/packs'

/** Day 37: the consultant's clients, each from the first call to the handover. */
export default function ClientPacksPage() {
  return <WorkspaceGate>{info => <Packs key={info.slug} info={info} />}</WorkspaceGate>
}

function Packs({ info }: { info: WorkspaceInfo }) {
  const [adding, setAdding] = useState(false)
  const q = useQuery({ queryKey: packsKey(info.slug), queryFn: () => api<PackRow[]>(ws(info.slug, '/client-packs')) })
  return (
    <section className="max-w-6xl space-y-5">
      <PageHeader title="Client packs" subtitle="From the first call to the handover: what to ask, which tools fit, what they cost and what to hand over"
        actions={info.canEdit && !adding && <Button onClick={() => setAdding(true)}>New client pack</Button>} />
      {adding && <NewPack info={info} onClose={() => setAdding(false)} />}
      {!q.data ? (q.isLoading ? <SkeletonRows rows={3} /> : <ErrorNote message={(q.error as Error | null)?.message ?? 'The client packs could not be loaded.'} />)
        : q.data.length === 0 ? <EmptyState title="No client packs yet" hint={info.canEdit ? 'Start one before your next first call.' : 'Someone who works here starts one.'} /> : (
          <ul aria-label="Client packs" className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
            {q.data.map(p => (
              <li key={p.id}>
                <Link to={`/client-packs/${p.id}`} className="block h-full space-y-2 rounded-card border border-line bg-surface p-4 text-sm shadow-sm hover:bg-sunken">
                  <span className="flex flex-wrap items-center gap-2"><span className="font-medium break-words">{p.client}</span>{p.sample && <Chip>Sample</Chip>}</span>
                  <span className="block text-muted">{p.stack ?? 'No stack chosen yet'}</span>
                  <span className="block text-label text-muted">{p.answered} of {p.questions} answers · {p.done} of {p.items} handover items</span>
                  <span className="block text-label text-muted">{p.updatedBy}, {formatDateTime(p.updatedAt)}</span>
                </Link>
              </li>
            ))}
          </ul>
        )}
    </section>
  )
}

function NewPack({ info, onClose }: { info: WorkspaceInfo; onClose: () => void }) {
  const qc = useQueryClient()
  const go = useNavigate()
  const [client, setClient] = useState('')
  const add = useMutation({
    mutationFn: () => apiPost<PackView>(ws(info.slug, '/client-packs'), { client }),
    onSuccess: v => { qc.setQueryData(packKey(info.slug, v.pack.id), v); void qc.invalidateQueries({ queryKey: packsKey(info.slug), exact: true }); void go(`/client-packs/${v.pack.id}`) },
  })
  return (
    <Card title="New client pack">
      <form className="max-w-prose space-y-3" onSubmit={(e: FormEvent) => { e.preventDefault(); add.mutate() }}>
        <Field label="Client" hint="The name of the business. It stands at the top of the report.">
          <input className={fieldClass} value={client} maxLength={120} required autoFocus onChange={e => setClient(e.target.value)} />
        </Field>
        {add.error && <ErrorNote message={add.error.message} details={(add.error as ApiError).details} />}
        <div className="flex gap-2">
          <Button type="submit" disabled={add.isPending}>{add.isPending ? 'Making it…' : 'Start'}</Button>
          <Button type="button" variant="quiet" onClick={onClose}>Cancel</Button>
        </div>
      </form>
    </Card>
  )
}
