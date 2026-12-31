import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type Pipeline, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import {
  channelLabel, delayLabel, delayUnits, newJourney, newStep, outcomeTone, triggerLabel,
  type Journey, type JourneyBody, type JourneyEventRow, type JourneyRunResult, type JourneySettings, type JourneyStep,
} from '../lib/journeys'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function JourneysPage() {
  return <WorkspaceGate>{info => <Journeys key={info.slug} info={info} />}</WorkspaceGate>
}

type Editing = { id: string | null; body: JourneyBody } | null

/** Day 9: timed messages started by a new lead, a stage move or a birthday. Every message passes the send check. */
function Journeys({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [editing, setEditing] = useState<Editing>(null)
  const journeys = useQuery({ queryKey: ['journeys', info.slug], queryFn: () => api<Journey[]>(ws(info.slug, '/journeys')) })
  const pipelines = useQuery({ queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')) })
  const settings = useQuery({ queryKey: ['journeys', info.slug, 'settings'], queryFn: () => api<JourneySettings>(ws(info.slug, '/journeys/settings')) })
  const run = useMutation({
    mutationFn: () => apiPost<JourneyRunResult>(ws(info.slug, '/journeys/run')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['journeys', info.slug] }),
  })
  const toggle = useMutation({
    mutationFn: (j: Journey) => apiPost<Journey>(ws(info.slug, `/journeys/${j.id}/active`), { active: !j.active }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['journeys', info.slug] }),
  })

  const edit = (j: Journey) => setEditing({
    id: j.id,
    body: {
      name: j.name, description: j.description, trigger: j.trigger, pipelineId: j.pipelineId, stageId: j.stageId, tagFilter: j.tagFilter,
      stopOnReply: j.stopOnReply, stopOnStageChange: j.stopOnStageChange, skipImported: j.skipImported, active: j.active,
      steps: j.steps.map(s => ({ ...s })),
    },
  })

  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title="Journeys"
        subtitle="Timed follow-ups started by a new lead, a stage move or a birthday. Every message passes the consent and texting-hours check."
        actions={info.canManage && !editing && (
          <div className="flex flex-wrap gap-2">
            <Button variant="quiet" disabled={run.isPending} onClick={() => run.mutate()}>{run.isPending ? 'Running…' : 'Run now'}</Button>
            <Button onClick={() => setEditing({ id: null, body: newJourney() })}>New journey</Button>
          </div>
        )} />
      {run.data && (
        <p role="status" className="text-sm text-muted">
          Ran a pass: {run.data.enrolled} enrolled, {run.data.stepsRun} steps run, {run.data.stopped} stopped, {run.data.completed} finished.
          The outbox sends queued messages within 30 seconds.
        </p>
      )}
      {run.error && <ErrorNote message={(run.error as Error).message} />}

      {editing && pipelines.data && (
        <Editor info={info} editing={editing} pipelines={pipelines.data} placeholders={settings.data?.placeholders ?? {}}
          onDone={() => { setEditing(null); qc.invalidateQueries({ queryKey: ['journeys', info.slug] }) }} />
      )}

      {settings.data && <SettingsCard info={info} settings={settings.data} />}

      {journeys.error && <ErrorNote message={(journeys.error as Error).message} />}
      {journeys.isLoading && <SkeletonRows rows={4} />}
      {journeys.data?.length === 0 && <EmptyState title="No journeys yet" hint="A manager can add one with New journey." />}
      <div className="space-y-4">
        {journeys.data?.map(j => (
          <Card key={j.id}>
            <div className="flex flex-wrap items-start justify-between gap-3">
              <div className="min-w-0">
                <h2 className="font-semibold">{j.name}</h2>
                {j.description && <p className="text-sm text-muted">{j.description}</p>}
                <div className="mt-2 flex flex-wrap gap-2">
                  <Chip tone="info">{triggerLabel[j.trigger]}{j.stageName ? `: ${j.stageName}` : ''}{j.tagFilter ? ` · tag ${j.tagFilter}` : ''}</Chip>
                  <Chip tone={j.active ? 'ok' : 'neutral'}>{j.active ? `On since ${formatDateTime(j.activeSince)}` : 'Off'}</Chip>
                  {j.pausedAt && <Link to="/war-room"><Chip tone="warn">Paused in the War room</Chip></Link>}
                  {j.stopOnReply && <Chip>Stops when they reply</Chip>}
                  {j.trigger === 'StageEntered' && j.stopOnStageChange && <Chip>Stops when the lead moves on</Chip>}
                </div>
              </div>
              {info.canManage && !editing && (
                <div className="flex gap-2">
                  <Button variant="quiet" onClick={() => edit(j)}>Edit</Button>
                  <Button variant={j.active ? 'quiet' : 'primary'} disabled={toggle.isPending} onClick={() => toggle.mutate(j)}>
                    {j.active ? 'Switch off' : 'Switch on'}
                  </Button>
                </div>
              )}
            </div>
            <ol className="mt-3 space-y-2 border-l-2 border-line pl-4">
              {j.steps.map((s, i) => (
                <li key={i} className="text-sm">
                  <p className="text-label text-muted">
                    Step {i + 1} · {delayLabel(s.delayMinutes)} · {s.action === 'NotifyTeam' ? 'Tell the team' : channelLabel[s.channel]}
                    {s.whatsAppTemplate && <> · WhatsApp template <code>{s.whatsAppTemplate}</code></>}
                  </p>
                  {s.subject && <p className="font-medium">{s.subject}</p>}
                  <p className="line-clamp-3 whitespace-pre-line">{s.body}</p>
                </li>
              ))}
            </ol>
            <p className="mt-3 flex flex-wrap gap-2 text-label">
              <Chip tone="info">{j.stats.active} in progress</Chip>
              <Chip tone="ok">{j.stats.completed} finished</Chip>
              <Chip>{j.stats.stopped} stopped</Chip>
              <Chip>{j.stats.messages} messages in 30 days</Chip>
              {j.stats.blocked > 0 && <Chip tone="bad">{j.stats.blocked} blocked by consent</Chip>}
            </p>
          </Card>
        ))}
      </div>
      <Activity info={info} />
    </section>
  )
}

function SettingsCard({ info, settings }: { info: WorkspaceInfo; settings: JourneySettings }) {
  const qc = useQueryClient()
  const [url, setUrl] = useState(settings.reviewUrl)
  const save = useMutation({
    mutationFn: () => apiSend<JourneySettings>('PUT', ws(info.slug, '/journeys/settings'), { reviewUrl: url }),
    onSuccess: data => qc.setQueryData(['journeys', info.slug, 'settings'], data),
  })
  return (
    <Card title="Settings">
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-64 flex-1">
          <Field label="Review link" hint="Fills {review_link}, for example your Google review page.">
            <input type="url" className={fieldClass} value={url} disabled={!info.canManage} onChange={e => setUrl(e.target.value)} />
          </Field>
        </div>
        {info.canManage && <Button variant="quiet" disabled={save.isPending || url === settings.reviewUrl} onClick={() => save.mutate()}>Save link</Button>}
      </div>
      {save.error && <div className="mt-2"><ErrorNote message={(save.error as ApiError).message} details={(save.error as ApiError).details} /></div>}
      <p className="mt-3 text-sm">
        <Chip tone={settings.n8nReady ? 'ok' : 'warn'}>{settings.n8nReady ? `Team alerts on (${settings.alertsPlatform ?? 'n8n'})` : 'Team alerts off'}</Chip>{' '}
        <span className="text-muted">{settings.n8nReady
          ? `"Tell the team" steps post to the GrowthDesk journey alerts flow in ${settings.alertsPlatform ?? 'n8n'}, which emails the lead's owner.`
          : '"Tell the team" steps are skipped until N8N_JOURNEY_WEBHOOK_URL and _KEY are set (see Automations).'}</span>
      </p>
    </Card>
  )
}

function Activity({ info }: { info: WorkspaceInfo }) {
  const events = useQuery({
    queryKey: ['journeys', info.slug, 'events'], queryFn: () => api<JourneyEventRow[]>(ws(info.slug, '/journeys/events')), refetchInterval: 20_000,
  })
  return (
    <Card title="Recent activity">
      {events.isLoading && <SkeletonRows rows={3} />}
      {events.error && <ErrorNote message={(events.error as Error).message} />}
      {events.data?.length === 0 && <p className="text-sm text-muted">Nothing yet. New leads and stage moves after a journey is switched on show here.</p>}
      {events.data && events.data.length > 0 && (
        <div className="overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead className="text-label text-muted">
              <tr><th className="py-1 pr-3 font-medium">When</th><th className="pr-3 font-medium">Contact</th><th className="pr-3 font-medium">Journey</th><th className="pr-3 font-medium">Result</th><th className="font-medium">Detail</th></tr>
            </thead>
            <tbody className="divide-y divide-line">
              {events.data.map(e => (
                <tr key={e.id} className="align-top">
                  <td className="whitespace-nowrap py-2 pr-3 text-muted">{formatDateTime(e.at)}</td>
                  <td className="pr-3"><Link to={`/contacts/${e.contactId}`} className="font-medium hover:text-brand">{e.contactName}</Link></td>
                  <td className="pr-3">{e.journey} · step {e.step}</td>
                  <td className="pr-3"><Chip tone={outcomeTone[e.outcome] ?? 'neutral'}>{e.outcome}</Chip></td>
                  <td className="text-muted">{e.detail}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  )
}

/** Splits minutes into the largest whole unit for the editor: 4320 → 3 days. */
function splitDelay(m: number) {
  const unit = [...delayUnits].reverse().find(u => m % u.minutes === 0 && m >= u.minutes) ?? delayUnits[0]
  return { amount: m / unit.minutes, unit: unit.minutes }
}

function Editor({ info, editing, pipelines, placeholders, onDone }: {
  info: WorkspaceInfo; editing: NonNullable<Editing>; pipelines: Pipeline[]; placeholders: Record<string, string>; onDone: () => void
}) {
  const [body, setBody] = useState<JourneyBody>(editing.body)
  const set = <K extends keyof JourneyBody>(k: K, v: JourneyBody[K]) => setBody(b => ({ ...b, [k]: v }))
  const setStep = (i: number, patch: Partial<JourneyStep>) =>
    setBody(b => ({ ...b, steps: b.steps.map((s, j) => (j === i ? { ...s, ...patch } : s)) }))
  const save = useMutation({
    mutationFn: () => editing.id
      ? apiSend<Journey>('PUT', ws(info.slug, `/journeys/${editing.id}`), body)
      : apiPost<Journey>(ws(info.slug, '/journeys'), body),
    onSuccess: onDone,
  })
  const error = save.error as ApiError | null

  return (
    <Card title={editing.id ? `Edit ${editing.body.name}` : 'New journey'}>
      <form className="space-y-4" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label="Name"><input required maxLength={80} className={fieldClass} value={body.name} onChange={e => set('name', e.target.value)} /></Field>
          <Field label="Description"><input maxLength={300} className={fieldClass} value={body.description} onChange={e => set('description', e.target.value)} /></Field>
          <Field label="Starts when">
            <select className={fieldClass} value={body.trigger} onChange={e => set('trigger', e.target.value as JourneyBody['trigger'])}>
              {Object.entries(triggerLabel).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
            </select>
          </Field>
          {body.trigger === 'StageEntered' && (
            <Field label="Stage">
              <select required className={fieldClass} value={body.stageId ?? ''} onChange={e => set('stageId', e.target.value || null)}>
                <option value="">Choose a stage</option>
                {pipelines.map(p => (
                  <optgroup key={p.id} label={p.name}>{p.stages.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}</optgroup>
                ))}
              </select>
            </Field>
          )}
          {body.trigger === 'LeadCreated' && (
            <Field label="Pipeline">
              <select className={fieldClass} value={body.pipelineId ?? ''} onChange={e => set('pipelineId', e.target.value || null)}>
                <option value="">Any pipeline</option>
                {pipelines.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
              </select>
            </Field>
          )}
          <Field label="Only contacts tagged" hint={body.trigger === 'Birthday' ? 'For example past-client.' : 'Optional.'}>
            <input maxLength={60} className={fieldClass} value={body.tagFilter ?? ''} onChange={e => set('tagFilter', e.target.value || null)} />
          </Field>
        </div>
        <fieldset className="flex flex-wrap gap-x-5 gap-y-2 text-sm">
          <legend className="sr-only">Options</legend>
          <label className="flex items-center gap-2"><input type="checkbox" checked={body.stopOnReply} onChange={e => set('stopOnReply', e.target.checked)} /> Stop when they reply</label>
          {body.trigger === 'StageEntered' && <label className="flex items-center gap-2"><input type="checkbox" checked={body.stopOnStageChange} onChange={e => set('stopOnStageChange', e.target.checked)} /> Stop when the lead moves on</label>}
          <label className="flex items-center gap-2"><input type="checkbox" checked={body.skipImported} onChange={e => set('skipImported', e.target.checked)} /> Skip CSV imports</label>
          <label className="flex items-center gap-2"><input type="checkbox" checked={body.active} onChange={e => set('active', e.target.checked)} /> Switched on</label>
        </fieldset>

        <ol className="space-y-3">
          {body.steps.map((s, i) => {
            const d = splitDelay(s.delayMinutes)
            const whatsApp = s.action === 'Message' && (s.channel === 'Best' || s.channel === 'WhatsApp')
            return (
              <li key={i} className="rounded-lg border border-line p-3">
                <div className="mb-2 flex items-center justify-between">
                  <p className="text-sm font-medium">Step {i + 1}</p>
                  <Button type="button" variant="quiet" disabled={body.steps.length === 1}
                    onClick={() => setBody(b => ({ ...b, steps: b.steps.filter((_, j) => j !== i) }))}>Remove</Button>
                </div>
                <div className="grid gap-3 sm:grid-cols-4">
                  <Field label="Wait">
                    <input type="number" min={0} className={fieldClass} value={d.amount}
                      onChange={e => setStep(i, { delayMinutes: Math.max(0, Math.round(Number(e.target.value) || 0)) * d.unit })} />
                  </Field>
                  <Field label="Unit">
                    <select className={fieldClass} value={d.unit} onChange={e => setStep(i, { delayMinutes: d.amount * Number(e.target.value) })}>
                      {delayUnits.map(u => <option key={u.minutes} value={u.minutes}>{u.label}</option>)}
                    </select>
                  </Field>
                  <Field label="Do">
                    <select className={fieldClass} value={s.action} onChange={e => setStep(i, { action: e.target.value as JourneyStep['action'] })}>
                      <option value="Message">Send a message</option>
                      <option value="NotifyTeam">Tell the team (alert)</option>
                    </select>
                  </Field>
                  {s.action === 'Message' && (
                    <Field label="Channel">
                      <select className={fieldClass} value={s.channel} onChange={e => setStep(i, { channel: e.target.value as JourneyStep['channel'] })}>
                        {Object.entries(channelLabel).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                      </select>
                    </Field>
                  )}
                </div>
                <p className="mt-1 text-label text-muted">{delayLabel(s.delayMinutes)}{i === 0 ? ' after the trigger' : ' after the step before'}.</p>
                {s.action === 'Message' && (s.channel === 'Email' || s.channel === 'Best') && (
                  <div className="mt-3"><Field label="Email subject" hint="Used when it goes by email.">
                    <input maxLength={200} className={fieldClass} value={s.subject ?? ''} onChange={e => setStep(i, { subject: e.target.value || null })} />
                  </Field></div>
                )}
                <div className="mt-3">
                  <Field label={s.action === 'NotifyTeam' ? 'Note for the team' : 'Message'}>
                    <textarea required maxLength={1000} rows={3} className={fieldClass} value={s.body} onChange={e => setStep(i, { body: e.target.value })} />
                  </Field>
                </div>
                {whatsApp && (
                  <div className="mt-3 grid gap-3 sm:grid-cols-3">
                    <Field label="WhatsApp template" hint="Used outside the 24-hour window.">
                      <input maxLength={120} placeholder="gd_speed_to_lead" className={fieldClass} value={s.whatsAppTemplate ?? ''}
                        onChange={e => setStep(i, { whatsAppTemplate: e.target.value || null })} />
                    </Field>
                    <Field label="Language"><input maxLength={10} placeholder="en_GB" className={fieldClass} value={s.templateLanguage ?? ''}
                      onChange={e => setStep(i, { templateLanguage: e.target.value || null })} /></Field>
                    <Field label="Values for {{1}}, {{2}}…"><input maxLength={200} placeholder="first_name,workspace" className={fieldClass}
                      value={s.templateParams ?? ''} onChange={e => setStep(i, { templateParams: e.target.value || null })} /></Field>
                  </div>
                )}
              </li>
            )
          })}
        </ol>
        <div className="flex flex-wrap items-center gap-3">
          <Button type="button" variant="quiet" disabled={body.steps.length >= 6}
            onClick={() => setBody(b => ({ ...b, steps: [...b.steps, { ...newStep(), delayMinutes: 1440 }] }))}>Add a step</Button>
          <p className="text-label text-muted">Placeholders: {Object.keys(placeholders).map(k => `{${k}}`).join(' ')}</p>
        </div>
        {error && <ErrorNote message={error.message} details={error.details} />}
        <div className="flex gap-2">
          <Button type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save journey'}</Button>
          <Button type="button" variant="quiet" onClick={onDone}>Cancel</Button>
        </div>
      </form>
    </Card>
  )
}
