import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type AuditRow, type Member, type MemberRole, type Pipeline, type Stage, type StageKind, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime, formatPhone } from '../lib/format'
import type { CallSettings } from '../lib/calls'
import { hourLabel, minuteChoices, weekdays, type BookingSettings } from '../lib/bookings'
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
      <Calls info={info} />
      <VoiceAgent info={info} />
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

/** Day 12: missed-call text-back. A call to the workspace's number rings the team's phone first; a call nobody takes
 *  gets one text, inside texting hours. */
function Calls({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({ queryKey: ['calls', info.slug], queryFn: () => api<CallSettings>(ws(info.slug, '/calls/settings')) })
  return (
    <Card title="Missed-call text-back">
      {q.isLoading && <SkeletonRows rows={2} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && <CallsForm key={JSON.stringify(q.data)} info={info} c={q.data} />}
    </Card>
  )
}

function CallsForm({ info, c }: { info: WorkspaceInfo; c: CallSettings }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ enabled: c.enabled, forwardTo: c.forwardTo, text: c.text })
  const dirty = form.enabled !== c.enabled || form.forwardTo !== c.forwardTo || form.text !== c.text
  const save = useMutation({
    mutationFn: () => apiSend<CallSettings>('PUT', ws(info.slug, '/calls/settings'), form),
    onSuccess: data => qc.setQueryData(['calls', info.slug], data),
  })
  const readOnly = !info.canManage
  const error = save.error as ApiError | null
  return (
    <div className="space-y-4 text-sm">
      <p className="text-muted">
        Calls to {c.number ? <span className="font-medium text-ink">{formatPhone(c.number)}</span> : 'the workspace number'} ring
        the phone below for 20 seconds. If nobody answers (or there is no phone to ring), the caller hears a short message
        and gets this text. A call at night is texted when texting hours open; someone who calls again within 4 hours
        isn't texted twice. Each call goes in the contact's call log.
      </p>
      <div className="flex flex-wrap gap-2">
        <Chip tone={c.missedLast7Days > 0 ? 'warn' : 'neutral'}>{c.missedLast7Days} missed</Chip>
        <Chip tone="ok">{c.textedBackLast7Days} texted back</Chip>
        <Chip>{c.answeredLast7Days} answered</Chip>
        <span className="text-label text-muted">last 7 days</span>
      </div>
      <label className="flex items-start gap-3">
        <input type="checkbox" className="mt-1 size-4 accent-brand" checked={form.enabled} disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, enabled: e.target.checked }))} />
        <span>
          <span className="font-medium">Text back missed calls</span>
          <span className="block text-muted">The text goes through the usual send check: an opt-out always wins.</span>
        </span>
      </label>
      <Field label="Ring this phone first" hint="The team's mobile, with +country. Empty: every call counts as missed.">
        <input className={fieldClass} maxLength={24} value={form.forwardTo} placeholder="+44 7700 900123" disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, forwardTo: e.target.value }))} />
      </Field>
      <Field label="The text" hint={`${form.text.length} / 320 · {first_name} and {workspace} are filled in · empty uses the default`}>
        <textarea className={`${fieldClass} min-h-20`} maxLength={320} value={form.text} placeholder={c.defaultText} disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, text: e.target.value }))} />
      </Field>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {!readOnly ? (
        <div className="flex flex-wrap items-center gap-3">
          <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-ok">Saved. The next call uses it.</span>}
        </div>
      ) : <p className="text-label text-muted">Only a workspace manager can change these.</p>}
    </div>
  )
}

/** Day 13: the voice booking agent (ElevenLabs) and the hours its diary offers. */
function VoiceAgent({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({ queryKey: ['bookings', info.slug, 'settings'], queryFn: () => api<BookingSettings>(ws(info.slug, '/bookings/settings')) })
  return (
    <Card title="Voice booking agent">
      {q.isLoading && <SkeletonRows rows={2} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && <VoiceAgentForm key={JSON.stringify(q.data)} info={info} v={q.data} />}
    </Card>
  )
}

function VoiceAgentForm({ info, v }: { info: WorkspaceInfo; v: BookingSettings }) {
  const qc = useQueryClient()
  const initial = { enabled: v.enabled, agentId: v.agentId, title: v.title, minutes: v.minutes, days: v.days,
    startHour: v.startHour, endHour: v.endHour, noticeHours: v.noticeHours }
  const [form, setForm] = useState(initial)
  const dirty = JSON.stringify(form) !== JSON.stringify(initial)
  const save = useMutation({
    mutationFn: () => apiSend<BookingSettings>('PUT', ws(info.slug, '/bookings/settings'), form),
    onSuccess: data => qc.setQueryData(['bookings', info.slug, 'settings'], data),
  })
  const readOnly = !info.canManage
  const error = save.error as ApiError | null
  const toggleDay = (d: number) => setForm(f => ({ ...f, days: f.days.includes(d) ? f.days.filter(x => x !== d) : [...f.days, d].sort() }))
  const hours = Array.from({ length: 25 }, (_, h) => h)
  return (
    <div className="space-y-4 text-sm">
      <p className="text-muted">
        An AI receptionist on ElevenLabs answers calls. It says the call is recorded, looks the caller up, offers free
        times from this diary and books or cancels them; each booking goes on the Bookings page with a confirmation text
        and a team alert. Its tools call {v.hookPath}/… with a shared key{v.toolKeySet ? '' : ', which is not set on this server yet, so they are refused'}.
      </p>
      <div className="flex flex-wrap gap-2">
        <Chip tone={v.enabled ? 'ok' : 'neutral'}>{v.enabled ? 'On' : 'Off'}</Chip>
        <Chip tone={v.toolKeySet ? 'ok' : 'warn'}>{v.toolKeySet ? 'Tool key set' : 'No tool key'}</Chip>
        <Chip tone="info">{v.upcomingCount} upcoming bookings</Chip>
        <Chip>{v.byVoiceLast7Days} by voice in 7 days</Chip>
      </div>
      <label className="flex items-start gap-3">
        <input type="checkbox" className="mt-1 size-4 accent-brand" checked={form.enabled} disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, enabled: e.target.checked }))} />
        <span>
          <span className="font-medium">Let the voice agent book</span>
          <span className="block text-muted">Off: the agent says the diary can't be reached and offers a call back.</span>
        </span>
      </label>
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="ElevenLabs agent ID" hint="From the agent's page in ElevenLabs; starts with agent_">
          <input className={fieldClass} maxLength={64} value={form.agentId} placeholder="agent_…" disabled={readOnly}
            onChange={e => setForm(f => ({ ...f, agentId: e.target.value.trim() }))} />
        </Field>
        <Field label="What is booked" hint={`Empty: ${v.defaultTitle}`}>
          <input className={fieldClass} maxLength={60} value={form.title} placeholder={v.defaultTitle} disabled={readOnly}
            onChange={e => setForm(f => ({ ...f, title: e.target.value }))} />
        </Field>
        <Field label="Length">
          <select className={fieldClass} value={form.minutes} disabled={readOnly} onChange={e => setForm(f => ({ ...f, minutes: Number(e.target.value) }))}>
            {minuteChoices.map(m => <option key={m} value={m}>{m} minutes</option>)}
          </select>
        </Field>
        <Field label="Notice" hint="How far ahead a booking must be">
          <select className={fieldClass} value={form.noticeHours} disabled={readOnly} onChange={e => setForm(f => ({ ...f, noticeHours: Number(e.target.value) }))}>
            {[0, 1, 2, 4, 12, 24, 48].map(n => <option key={n} value={n}>{n === 0 ? 'None' : `${n} hours`}</option>)}
          </select>
        </Field>
        <Field label="From">
          <select className={fieldClass} value={form.startHour} disabled={readOnly} onChange={e => setForm(f => ({ ...f, startHour: Number(e.target.value) }))}>
            {hours.slice(0, 24).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
          </select>
        </Field>
        <Field label="Until">
          <select className={fieldClass} value={form.endHour} disabled={readOnly} onChange={e => setForm(f => ({ ...f, endHour: Number(e.target.value) }))}>
            {hours.slice(1).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
          </select>
        </Field>
      </div>
      <fieldset>
        <legend className="mb-1 font-medium">Days ({info.timeZone})</legend>
        <div className="flex flex-wrap gap-3">
          {[1, 2, 3, 4, 5, 6, 0].map(d => (
            <label key={d} className="flex items-center gap-1.5">
              <input type="checkbox" className="size-4 accent-brand" checked={form.days.includes(d)} disabled={readOnly} onChange={() => toggleDay(d)} />
              {weekdays[d]}
            </label>
          ))}
        </div>
      </fieldset>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {!readOnly ? (
        <div className="flex flex-wrap items-center gap-3">
          <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-ok">Saved. The agent's next call uses it.</span>}
        </div>
      ) : <p className="text-label text-muted">Only a workspace manager can change these.</p>}
    </div>
  )
}
