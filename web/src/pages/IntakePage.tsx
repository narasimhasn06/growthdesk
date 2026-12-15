import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import {
  countries, intakeKinds, outcomeTone, ws, type IntakeEvent, type IntakeKind, type IntakeResult, type IntakeSource,
  type IntakeSourceWithKey, type Pipeline, type RoutingMode, type WorkspaceInfo,
} from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, LinkButton, PageHeader, SkeletonRows, fieldClass } from '../components/ui'
import { TemperatureChip } from '../components/Score'

export default function IntakePage() {
  return <WorkspaceGate>{info => <Intake key={info.slug} info={info} />}</WorkspaceGate>
}

const kindLabel = (k: IntakeKind) => intakeKinds.find(i => i.kind === k)?.label ?? k

function Intake({ info }: { info: WorkspaceInfo }) {
  if (!info.canManage)
    return (
      <section className="max-w-5xl">
        <PageHeader title="Lead intake" subtitle={info.name} />
        <EmptyState title="Managers set up lead intake" hint="New leads from forms, portals and ads arrive in the pipeline. Ask a workspace manager if one is missing." />
      </section>
    )
  return (
    <section className="max-w-6xl space-y-5">
      <PageHeader title="Lead intake" subtitle={`Where ${info.name} leads come from, and who gets them`}
        actions={<LinkButton to="/import">Import CSV</LinkButton>} />
      <Routing info={info} />
      <Sources info={info} />
      <Events info={info} />
    </section>
  )
}

function Routing({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ defaultCountry: info.defaultCountry || 'GB', routingMode: info.routingMode })
  const save = useMutation({
    mutationFn: () => apiSend<WorkspaceInfo>('PUT', ws(info.slug, '/settings'), form),
    onSuccess: data => { qc.setQueryData(['ws', info.slug], data); qc.invalidateQueries({ queryKey: ['audit', info.slug] }) },
  })
  const dirty = form.defaultCountry !== info.defaultCountry || form.routingMode !== info.routingMode
  const error = save.error as ApiError | null
  return (
    <Card title="Routing and phone numbers">
      <form className="grid gap-3 md:grid-cols-[1fr_1fr_auto]" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <Field label="Phone country" hint="Numbers typed without + are read as this country and stored as +country.">
          <select className={fieldClass} value={form.defaultCountry} onChange={e => setForm(f => ({ ...f, defaultCountry: e.target.value }))}>
            {countries.map(c => <option key={c.code} value={c.code}>{c.name}</option>)}
          </select>
        </Field>
        <Field label="New leads go to" hint="A contact who already has someone working them stays with that person.">
          <select className={fieldClass} value={form.routingMode} onChange={e => setForm(f => ({ ...f, routingMode: e.target.value as RoutingMode }))}>
            <option value="RoundRobin">Seats in turn (round robin)</option>
            <option value="Manual">Nobody: a manager assigns them</option>
          </select>
        </Field>
        <div className="flex items-start md:pt-6"><Button type="submit" disabled={!dirty || save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button></div>
      </form>
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
    </Card>
  )
}

type Revealed = { source: IntakeSource; key: string }

function Sources({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const key = ['intake-sources', info.slug]
  const list = useQuery({ queryKey: key, queryFn: () => api<IntakeSource[]>(ws(info.slug, '/intake/sources')) })
  const pipelines = useQuery({ queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')) })
  const [form, setForm] = useState({ kind: 'WebForm' as IntakeKind, name: '', pipelineId: '', tags: '' })
  const [revealed, setRevealed] = useState<Revealed | null>(null)
  const [sample, setSample] = useState<{ source: string; results: IntakeResult[] } | null>(null)
  const refresh = () => {
    qc.invalidateQueries({ queryKey: key })
    qc.invalidateQueries({ queryKey: ['intake-events', info.slug] })
    qc.invalidateQueries({ queryKey: ['audit', info.slug] })
  }

  const create = useMutation({
    mutationFn: () => apiPost<IntakeSourceWithKey>(ws(info.slug, '/intake/sources'), {
      kind: form.kind, name: form.name, pipelineId: form.pipelineId || null,
      tags: form.tags.split(',').map(t => t.trim()).filter(Boolean),
    }),
    onSuccess: r => { setRevealed(r); setForm(f => ({ ...f, name: '', tags: '' })); refresh() },
  })
  const rotate = useMutation({
    mutationFn: (s: IntakeSource) => apiPost<IntakeSourceWithKey>(ws(info.slug, `/intake/sources/${s.id}/rotate-key`)),
    onSuccess: r => { setRevealed(r); refresh() },
  })
  const toggle = useMutation({
    mutationFn: (s: IntakeSource) => apiSend<IntakeSource>('PUT', ws(info.slug, `/intake/sources/${s.id}`),
      { name: s.name, pipelineId: s.pipelineId, tags: s.tags, active: !s.active }),
    onSuccess: refresh,
  })
  const send = useMutation({
    mutationFn: (s: IntakeSource) => apiPost<{ results: IntakeResult[] }>(ws(info.slug, `/intake/sources/${s.id}/sample`)),
    onSuccess: (r, s) => {
      setSample({ source: s.name, results: r.results })
      refresh()
      qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
      qc.invalidateQueries({ queryKey: ['leads', info.slug] })
      qc.invalidateQueries({ queryKey: ['workspaces'] })
    },
  })
  const error = (create.error ?? rotate.error ?? toggle.error ?? send.error) as ApiError | null
  const busy = rotate.isPending || toggle.isPending || send.isPending

  return (
    <Card title="Sources">
      <p className="mb-3 text-label text-muted">
        Each source has its own secret key. Senders post to the webhook with the key; nothing else is needed, no sign-in.
        The key is shown once, when the source is made or given a new key.
      </p>
      {revealed && <KeyPanel info={info} revealed={revealed} onClose={() => setRevealed(null)} />}
      {sample && (
        <div className="mb-3 rounded-lg border border-line bg-sunken p-3 text-sm" role="status">
          <p className="font-medium">Sample sent through “{sample.source}”</p>
          {sample.results.map((r, i) => (
            <p key={i} className="mt-1 flex flex-wrap items-center gap-2">
              <Chip tone={outcomeTone[r.outcome]}>{r.outcome}</Chip>
              <TemperatureChip temperature={r.temperature} />
              {r.leadId && <Link to={`/leads/${r.leadId}`} className="text-brand hover:underline">Open the lead</Link>}
              {r.assignedTo && <span className="text-muted">to {r.assignedTo}</span>}
              {r.reason && <span className="text-muted">{r.reason}</span>}
            </p>
          ))}
          <p className="mt-1 text-label text-muted">Send it again to see de-duplication: forms and quizzes merge, Zillow and Meta come back as Duplicate.</p>
          <button className="mt-1 text-label text-brand hover:underline" onClick={() => setSample(null)}>Dismiss</button>
        </div>
      )}
      {list.isLoading && <SkeletonRows rows={3} />}
      {list.data?.length === 0 && <p className="text-sm text-muted">No sources yet. Add one below, then send it a sample lead.</p>}
      {list.data && list.data.length > 0 && (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="text-left text-label text-muted">
              <tr><th className="py-2 pr-3">Source</th><th className="py-2 pr-3">Key</th><th className="py-2 pr-3">Pipeline</th>
                <th className="py-2 pr-3">Received</th><th className="py-2 pr-3">Status</th><th className="py-2 pr-3" /></tr>
            </thead>
            <tbody>
              {list.data.map(s => (
                <tr key={s.id} className="border-t border-line align-top">
                  <td className="py-2 pr-3"><span className="font-medium">{s.name}</span>
                    <span className="block text-label text-muted">{kindLabel(s.kind)}{s.tags.length > 0 && ` · tags ${s.tags.join(', ')}`}</span></td>
                  <td className="py-2 pr-3 font-mono text-label text-muted">{s.keyPrefix}…</td>
                  <td className="py-2 pr-3">{s.pipelineName ?? 'Default'}</td>
                  <td className="py-2 pr-3">{s.receivedCount}
                    {s.lastReceivedAt && <span className="block text-label text-muted">last {formatDateTime(s.lastReceivedAt)}</span>}</td>
                  <td className="py-2 pr-3"><Chip tone={s.active ? 'ok' : 'neutral'}>{s.active ? 'On' : 'Off'}</Chip></td>
                  <td className="py-2 pr-3">
                    <span className="flex flex-wrap gap-x-3 gap-y-1 text-label">
                      <button className="text-brand hover:underline disabled:opacity-40" disabled={busy || !s.active} onClick={() => send.mutate(s)}>Send a sample</button>
                      <button className="text-brand hover:underline disabled:opacity-40" disabled={busy} onClick={() => rotate.mutate(s)}>New key</button>
                      <button className="text-brand hover:underline disabled:opacity-40" disabled={busy} onClick={() => toggle.mutate(s)}>{s.active ? 'Turn off' : 'Turn on'}</button>
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <form className="mt-4 grid gap-3 border-t border-line pt-4 md:grid-cols-2 lg:grid-cols-4" onSubmit={e => { e.preventDefault(); create.mutate() }}>
        <Field label="Kind" hint={intakeKinds.find(k => k.kind === form.kind)?.hint}>
          <select className={fieldClass} value={form.kind} onChange={e => setForm(f => ({ ...f, kind: e.target.value as IntakeKind }))}>
            {intakeKinds.map(k => <option key={k.kind} value={k.kind}>{k.label}</option>)}
          </select>
        </Field>
        <Field label="Name"><input required maxLength={80} placeholder="e.g. Homepage valuation form" className={fieldClass}
          value={form.name} onChange={e => setForm(f => ({ ...f, name: e.target.value }))} /></Field>
        <Field label="Pipeline">
          <select className={fieldClass} value={form.pipelineId} onChange={e => setForm(f => ({ ...f, pipelineId: e.target.value }))}>
            <option value="">Default pipeline</option>
            {pipelines.data?.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </Field>
        <Field label="Tags" hint="Added to every contact from this source."><input className={fieldClass} placeholder="seller, spring-campaign"
          value={form.tags} onChange={e => setForm(f => ({ ...f, tags: e.target.value }))} /></Field>
        <div><Button type="submit" disabled={create.isPending}>{create.isPending ? 'Adding…' : 'Add source'}</Button></div>
      </form>
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
    </Card>
  )
}

function KeyPanel({ info, revealed, onClose }: { info: WorkspaceInfo; revealed: Revealed; onClose: () => void }) {
  const url = `${window.location.origin}${revealed.source.hookPath}`
  const [copied, setCopied] = useState('')
  const copy = async (what: string, text: string) => {
    try { await navigator.clipboard.writeText(text); setCopied(what) } catch { setCopied('') }
  }
  const sample = revealed.source.kind === 'MetaLeadAd'
    ? `{"entry":[{"changes":[{"field":"leadgen","value":{"leadgen_id":"test-1","field_data":[{"name":"full_name","values":["Test Lead"]},{"name":"email","values":["test.lead@example.com"]}]}}]}]}`
    : `{"firstName":"Test","lastName":"Lead","email":"test.lead@example.com","phone":"07700 900199","message":"Hello"}`
  const powershell = `Invoke-RestMethod -Method Post '${url}' -ContentType 'application/json' -Headers @{ 'X-GrowthDesk-Key' = '${revealed.key}' } -Body '${sample}'`
  return (
    <div className="mb-4 rounded-lg border border-warn/40 bg-warn-soft p-4 text-sm" role="alert">
      <p className="font-semibold text-warn">Copy this key now. It is not shown again.</p>
      <p className="mt-1 text-muted">Source “{revealed.source.name}” in {info.name}. Keep the key in a password manager or an n8n credential, never in a page's code.</p>
      <dl className="mt-3 space-y-2">
        <div><dt className="text-label text-muted">Webhook URL (POST, JSON or form fields)</dt>
          <dd className="flex flex-wrap items-center gap-2"><code className="break-all rounded bg-surface px-2 py-1">{url}</code>
            <button className="text-label text-brand hover:underline" onClick={() => copy('url', url)}>{copied === 'url' ? 'Copied' : 'Copy'}</button></dd></div>
        <div><dt className="text-label text-muted">Header X-GrowthDesk-Key (or ?key= on the URL)</dt>
          <dd className="flex flex-wrap items-center gap-2"><code className="break-all rounded bg-surface px-2 py-1">{revealed.key}</code>
            <button className="text-label text-brand hover:underline" onClick={() => copy('key', revealed.key)}>{copied === 'key' ? 'Copied' : 'Copy'}</button></dd></div>
        <div><dt className="text-label text-muted">Try it from PowerShell</dt>
          <dd className="flex flex-wrap items-start gap-2"><code className="block max-w-full overflow-x-auto whitespace-pre rounded bg-surface px-2 py-1 text-label">{powershell}</code>
            <button className="text-label text-brand hover:underline" onClick={() => copy('ps', powershell)}>{copied === 'ps' ? 'Copied' : 'Copy'}</button></dd></div>
      </dl>
      <Button variant="quiet" className="mt-3" onClick={onClose}>I have saved the key</Button>
    </div>
  )
}

function Events({ info }: { info: WorkspaceInfo }) {
  const list = useQuery({
    queryKey: ['intake-events', info.slug],
    queryFn: () => api<IntakeEvent[]>(ws(info.slug, '/intake/events?take=50')),
    refetchInterval: 15_000,
  })
  return (
    <Card title="Recent leads received (last 50)">
      {list.isLoading && <SkeletonRows rows={3} />}
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {list.data?.length === 0 && <p className="text-sm text-muted">Nothing received yet. Send a sample from a source above.</p>}
      {list.data && list.data.length > 0 && (
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="text-left text-label text-muted">
              <tr><th className="py-2 pr-3">When</th><th className="py-2 pr-3">From</th><th className="py-2 pr-3">Outcome</th>
                <th className="py-2 pr-3">Contact and lead</th><th className="py-2 pr-3">Assigned</th><th className="py-2 pr-3">Notes</th></tr>
            </thead>
            <tbody>
              {list.data.map(e => (
                <tr key={e.id} className="border-t border-line align-top">
                  <td className="whitespace-nowrap py-2 pr-3 text-muted">{formatDateTime(e.receivedAt)}</td>
                  <td className="py-2 pr-3">{e.sourceName ?? e.channel}<span className="block text-label text-muted">{e.channel}</span></td>
                  <td className="py-2 pr-3"><Chip tone={outcomeTone[e.outcome]}>{e.outcome}</Chip></td>
                  <td className="py-2 pr-3">
                    {e.contactId ? <Link to={`/contacts/${e.contactId}`} className="font-medium hover:text-brand">{e.contactName ?? 'Contact'}</Link> : '—'}
                    {e.leadId && <Link to={`/leads/${e.leadId}`} className="block text-label text-brand hover:underline">{e.leadTitle ?? 'Lead'}</Link>}
                  </td>
                  <td className="py-2 pr-3">{e.assignedName ?? <span className="text-muted">—</span>}</td>
                  <td className="py-2 pr-3 text-label text-muted">{e.reason ?? ''}<span className="block">{e.summary}</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  )
}
