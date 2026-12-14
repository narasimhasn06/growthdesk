import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type AuditRow, type Member, type MemberRole, type Pipeline, type Stage, type StageKind, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function WorkspacePage() {
  return <WorkspaceGate>{info => <Workspace key={info.slug} info={info} />}</WorkspaceGate>
}

function Workspace({ info }: { info: WorkspaceInfo }) {
  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title={info.name} subtitle={`${info.industry} · ${info.timeZone} · ${info.currency} · you are ${info.myRole}`} />
      <Members info={info} />
      <Pipelines info={info} />
      {info.canManage && <Audit info={info} />}
    </section>
  )
}

const roles: MemberRole[] = ['Manager', 'Seat', 'Viewer']

function Members({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const key = ['members', info.slug]
  const list = useQuery({ queryKey: key, queryFn: () => api<Member[]>(ws(info.slug, '/members')) })
  const [form, setForm] = useState({ email: '', displayName: '', role: 'Seat' as MemberRole })
  const refresh = () => { qc.invalidateQueries({ queryKey: key }); qc.invalidateQueries({ queryKey: ['audit', info.slug] }) }
  const add = useMutation({
    mutationFn: () => apiPost<Member>(ws(info.slug, '/members'), form),
    onSuccess: () => { setForm({ email: '', displayName: '', role: 'Seat' }); refresh() },
  })
  const update = useMutation({
    mutationFn: (m: { id: string; role: MemberRole; active: boolean }) => apiSend<Member>('PUT', ws(info.slug, `/members/${m.id}`), m),
    onSuccess: refresh,
  })
  const error = (add.error ?? update.error) as ApiError | null

  return (
    <Card title="Members">
      <p className="mb-3 text-label text-muted">Managers see every lead. Seats see only leads assigned to them. Viewers read only. Platform admins manage every workspace.</p>
      {list.isLoading && <SkeletonRows rows={3} />}
      {list.data && (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="text-left text-label text-muted">
              <tr><th className="py-2 pr-3">Name</th><th className="py-2 pr-3">Email</th><th className="py-2 pr-3">Role</th><th className="py-2 pr-3">Status</th></tr>
            </thead>
            <tbody>
              {list.data.map(m => (
                <tr key={m.id} className="border-t border-line">
                  <td className="py-2 pr-3 font-medium">{m.displayName}</td>
                  <td className="py-2 pr-3 text-muted">{m.email}</td>
                  <td className="py-2 pr-3">
                    {info.canManage ? (
                      <select aria-label={`Role of ${m.displayName}`} value={m.role} disabled={update.isPending}
                        onChange={e => update.mutate({ id: m.id, role: e.target.value as MemberRole, active: m.active })}
                        className="rounded-md border border-line bg-surface px-2 py-1 text-sm">
                        {roles.map(r => <option key={r}>{r}</option>)}
                      </select>
                    ) : m.role}
                  </td>
                  <td className="py-2 pr-3">
                    <span className="flex flex-wrap items-center gap-2">
                      <Chip tone={m.active ? 'ok' : 'neutral'}>{m.active ? 'Active' : 'Removed'}</Chip>
                      {!m.signedIn && m.active && <Chip tone="warn">Not signed in yet</Chip>}
                      {info.canManage && (
                        <button className="text-label text-brand hover:underline" disabled={update.isPending}
                          onClick={() => update.mutate({ id: m.id, role: m.role, active: !m.active })}>
                          {m.active ? 'Remove' : 'Restore'}
                        </button>
                      )}
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {info.canManage && (
        <form className="mt-4 grid gap-3 border-t border-line pt-4 md:grid-cols-4" onSubmit={e => { e.preventDefault(); add.mutate() }}>
          <Field label="Email" hint="They sign in with this address."><input type="email" required className={fieldClass} value={form.email} onChange={e => setForm(f => ({ ...f, email: e.target.value }))} /></Field>
          <Field label="Name"><input required maxLength={120} className={fieldClass} value={form.displayName} onChange={e => setForm(f => ({ ...f, displayName: e.target.value }))} /></Field>
          <Field label="Role">
            <select className={fieldClass} value={form.role} onChange={e => setForm(f => ({ ...f, role: e.target.value as MemberRole }))}>
              {roles.map(r => <option key={r}>{r}</option>)}
            </select>
          </Field>
          <div className="flex items-start pt-6"><Button type="submit" disabled={add.isPending}>Add member</Button></div>
        </form>
      )}
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
    </Card>
  )
}

function Pipelines({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const list = useQuery({ queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')) })
  const [name, setName] = useState('')
  const create = useMutation({
    mutationFn: () => apiPost<Pipeline>(ws(info.slug, '/pipelines'), { name }),
    onSuccess: () => { setName(''); qc.invalidateQueries({ queryKey: ['pipelines', info.slug] }) },
  })
  return (
    <Card title="Pipelines and stages">
      {list.isLoading && <SkeletonRows rows={3} />}
      <div className="space-y-4">
        {list.data?.map(p => <PipelineEditor key={p.id} info={info} pipeline={p} />)}
      </div>
      {info.canManage && (
        <form className="mt-4 flex flex-wrap items-end gap-2 border-t border-line pt-4" onSubmit={e => { e.preventDefault(); create.mutate() }}>
          <Field label="New pipeline"><input required maxLength={80} className={fieldClass} value={name} onChange={e => setName(e.target.value)} /></Field>
          <Button type="submit" disabled={create.isPending}>Add pipeline</Button>
        </form>
      )}
      {create.error && <div className="mt-3"><ErrorNote message={(create.error as ApiError).message} details={(create.error as ApiError).details} /></div>}
    </Card>
  )
}

const kindTone = { Open: 'info', Won: 'ok', Lost: 'bad' } as const

function PipelineEditor({ info, pipeline }: { info: WorkspaceInfo; pipeline: Pipeline }) {
  const qc = useQueryClient()
  const stages = [...pipeline.stages].sort((a, b) => a.position - b.position)
  const [newStage, setNewStage] = useState({ name: '', kind: 'Open' as StageKind })
  const [renaming, setRenaming] = useState<Stage | null>(null)
  const done = () => {
    qc.invalidateQueries({ queryKey: ['pipelines', info.slug] })
    qc.invalidateQueries({ queryKey: ['audit', info.slug] })
  }
  const run = useMutation({ mutationFn: (fn: () => Promise<unknown>) => fn(), onSuccess: done })
  const move = (index: number, by: -1 | 1) => {
    const ids = stages.map(s => s.id)
    ;[ids[index], ids[index + by]] = [ids[index + by], ids[index]]
    run.mutate(() => apiSend('PUT', ws(info.slug, `/pipelines/${pipeline.id}/stage-order`), { stageIds: ids }))
  }
  const error = run.error as ApiError | null

  return (
    <div className="rounded-lg border border-line p-3">
      <h3 className="mb-2 font-semibold">{pipeline.name}{pipeline.isDefault && <span className="ml-2 text-label font-normal text-muted">default</span>}</h3>
      <ol className="space-y-1">
        {stages.map((s, i) => (
          <li key={s.id} className="flex flex-wrap items-center gap-2 text-sm">
            <span className="w-6 text-right text-label text-muted">{i + 1}</span>
            {renaming?.id === s.id ? (
              <form className="flex flex-wrap items-center gap-2" onSubmit={e => {
                e.preventDefault()
                run.mutate(() => apiSend('PUT', ws(info.slug, `/stages/${s.id}`), { name: renaming.name, kind: renaming.kind }))
                setRenaming(null)
              }}>
                <input aria-label="Stage name" required maxLength={80} className={`${fieldClass} !w-48`} value={renaming.name}
                  onChange={e => setRenaming({ ...renaming, name: e.target.value })} />
                <select aria-label="Stage kind" className="rounded-md border border-line bg-surface px-2 py-1" value={renaming.kind}
                  onChange={e => setRenaming({ ...renaming, kind: e.target.value as StageKind })}>
                  <option>Open</option><option>Won</option><option>Lost</option>
                </select>
                <Button type="submit" variant="quiet">Save</Button>
                <button type="button" className="text-label text-muted" onClick={() => setRenaming(null)}>Cancel</button>
              </form>
            ) : (
              <>
                <span className="min-w-40 font-medium">{s.name}</span>
                <Chip tone={kindTone[s.kind]}>{s.kind}</Chip>
                {info.canManage && (
                  <span className="flex gap-2 text-label">
                    <button className="text-brand hover:underline disabled:opacity-40" disabled={i === 0 || run.isPending} onClick={() => move(i, -1)} aria-label={`Move ${s.name} up`}>Up</button>
                    <button className="text-brand hover:underline disabled:opacity-40" disabled={i === stages.length - 1 || run.isPending} onClick={() => move(i, 1)} aria-label={`Move ${s.name} down`}>Down</button>
                    <button className="text-brand hover:underline" onClick={() => setRenaming(s)}>Edit</button>
                    <button className="text-bad hover:underline" disabled={run.isPending}
                      onClick={() => run.mutate(() => apiDelete(ws(info.slug, `/stages/${s.id}`)))}>Delete</button>
                  </span>
                )}
              </>
            )}
          </li>
        ))}
      </ol>
      {info.canManage && (
        <form className="mt-3 flex flex-wrap items-center gap-2" onSubmit={e => {
          e.preventDefault()
          run.mutate(() => apiPost(ws(info.slug, `/pipelines/${pipeline.id}/stages`), newStage))
          setNewStage({ name: '', kind: 'Open' })
        }}>
          <input aria-label={`New stage in ${pipeline.name}`} placeholder="New stage" required maxLength={80}
            className={`${fieldClass} !w-48`} value={newStage.name} onChange={e => setNewStage(n => ({ ...n, name: e.target.value }))} />
          <select aria-label="Kind" className="rounded-md border border-line bg-surface px-2 py-1 text-sm" value={newStage.kind}
            onChange={e => setNewStage(n => ({ ...n, kind: e.target.value as StageKind }))}>
            <option>Open</option><option>Won</option><option>Lost</option>
          </select>
          <Button type="submit" variant="quiet" disabled={run.isPending}>Add stage</Button>
        </form>
      )}
      {error && <div className="mt-2"><ErrorNote message={error.message} details={error.details} /></div>}
    </div>
  )
}

function Audit({ info }: { info: WorkspaceInfo }) {
  const list = useQuery({ queryKey: ['audit', info.slug], queryFn: () => api<AuditRow[]>(ws(info.slug, '/audit')) })
  return (
    <Card title="Audit log (last 100)">
      {list.isLoading && <SkeletonRows rows={3} />}
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {list.data?.length === 0 && <p className="text-sm text-muted">Nothing recorded yet. Changes and contact views appear here.</p>}
      <ul className="divide-y divide-line text-sm">
        {list.data?.map(a => (
          <li key={a.id} className="flex flex-wrap gap-x-3 py-2">
            <span className="text-muted">{formatDateTime(a.at)}</span>
            <span className="font-medium">{a.action} {a.entity}</span>
            <span className="text-muted">{a.userEmail ?? 'system'}</span>
            <span className="text-muted">{a.details?.replace(`ws=${info.slug};`, '').trim()}</span>
          </li>
        ))}
      </ul>
    </Card>
  )
}
