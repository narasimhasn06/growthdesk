import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import {
  hourLabel, ruleKinds, ruleNeedsValue, ws, type ScoreRuleKind, type ScoringRule, type ScoringSettings, type WorkspaceInfo,
} from '../lib/crm'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { TemperatureChip } from '../components/Score'
import { Button, Card, Chip, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function ScoringPage() {
  return <WorkspaceGate>{info => <Scoring key={info.slug} info={info} />}</WorkspaceGate>
}

function Scoring({ info }: { info: WorkspaceInfo }) {
  const settings = useQuery({ queryKey: ['scoring', info.slug], queryFn: () => api<ScoringSettings>(ws(info.slug, '/scoring')) })
  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title="Scoring and texting hours"
        subtitle={info.canManage ? 'How leads become Hot, Warm or Cool, and when texts may go out' : 'How leads are scored (read-only for your role)'} />
      {settings.error && <ErrorNote message={(settings.error as Error).message} />}
      {settings.isLoading && <SkeletonRows rows={5} />}
      {settings.data && <Rules info={info} settings={settings.data} />}
      <TextingHours info={info} />
    </section>
  )
}

const blankRule: ScoringRule = { id: null, kind: 'HasTag', value: '', points: 10, label: '', active: true }

function Rules({ info, settings }: { info: WorkspaceInfo; settings: ScoringSettings }) {
  const qc = useQueryClient()
  const [hotAt, setHotAt] = useState(settings.hotAt)
  const [warmAt, setWarmAt] = useState(settings.warmAt)
  const [rules, setRules] = useState<ScoringRule[]>(settings.rules)
  const [done, setDone] = useState<string | null>(null)
  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['leads', info.slug] })
    qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
    qc.invalidateQueries({ queryKey: ['audit', info.slug] })
  }
  const save = useMutation({
    mutationFn: () => apiSend<{ settings: ScoringSettings; rescored: number }>('PUT', ws(info.slug, '/scoring'), {
      hotAt, warmAt, rules: rules.map(r => ({ ...r, value: ruleNeedsValue(r.kind) ? r.value : '' })),
    }),
    onSuccess: r => {
      setDone(`Saved. ${r.rescored} open lead${r.rescored === 1 ? '' : 's'} rescored.`)
      setRules(r.settings.rules)
      setHotAt(r.settings.hotAt)
      setWarmAt(r.settings.warmAt)
      qc.setQueryData(['scoring', info.slug], r.settings)
      refresh()
    },
  })
  const rescore = useMutation({
    mutationFn: () => apiPost<{ rescored: number }>(ws(info.slug, '/scoring/rescore')),
    onSuccess: r => { setDone(`${r.rescored} open lead${r.rescored === 1 ? '' : 's'} rescored.`); refresh() },
  })
  const change = (i: number, patch: Partial<ScoringRule>) => { setDone(null); setRules(rs => rs.map((r, j) => (j === i ? { ...r, ...patch } : r))) }
  const move = (i: number, by: -1 | 1) => setRules(rs => {
    const next = [...rs]
    ;[next[i], next[i + by]] = [next[i + by], next[i]]
    return next
  })
  const dirty = hotAt !== settings.hotAt || warmAt !== settings.warmAt || JSON.stringify(rules) !== JSON.stringify(settings.rules)
  const error = (save.error ?? rescore.error) as ApiError | null
  const edit = info.canManage
  const max = rules.filter(r => r.active).reduce((sum, r) => sum + Math.max(0, r.points), 0)

  return (
    <>
      <Card title="Bands">
        <div className="flex flex-wrap items-end gap-4 text-sm">
          <Field label="Hot from">
            <input type="number" min={2} max={100} disabled={!edit} className={`${fieldClass} !w-24`} value={hotAt}
              onChange={e => { setDone(null); setHotAt(Number(e.target.value)) }} />
          </Field>
          <Field label="Warm from">
            <input type="number" min={1} max={99} disabled={!edit} className={`${fieldClass} !w-24`} value={warmAt}
              onChange={e => { setDone(null); setWarmAt(Number(e.target.value)) }} />
          </Field>
          <p className="flex flex-wrap items-center gap-2 pb-2 text-muted">
            <TemperatureChip temperature="Hot" /> {hotAt}–100
            <TemperatureChip temperature="Warm" /> {warmAt}–{hotAt - 1}
            <TemperatureChip temperature="Cool" /> 0–{warmAt - 1}
          </p>
        </div>
        <p className="mt-3 text-label text-muted">
          Each matching rule adds its points; the total stays between 0 and 100. A contact shows its hottest open lead.{' '}
          {settings.aiProvider
            ? <>One-line reasons are written by <b>{settings.aiProvider}</b> when a lead changes band (masked text, one sentence, never the score).</>
            : <>AI reasons are off (no AI provider configured), so reasons list the rules that matched.</>}
        </p>
      </Card>

      <Card title={`Rules (${rules.length})`}>
        <p className="mb-3 text-label text-muted">Most a lead can reach with these rules: {Math.min(100, max)}.</p>
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="text-left text-label text-muted">
              <tr><th className="py-2 pr-2">On</th><th className="py-2 pr-2">When</th><th className="py-2 pr-2">Value</th>
                <th className="py-2 pr-2">Points</th><th className="py-2 pr-2">Shown as</th>{edit && <th className="py-2" />}</tr>
            </thead>
            <tbody>
              {rules.map((r, i) => {
                const kind = ruleKinds.find(k => k.kind === r.kind)
                return (
                  <tr key={i} className="border-t border-line align-top">
                    <td className="py-2 pr-2">
                      <input type="checkbox" aria-label={`Rule ${i + 1} on`} disabled={!edit} checked={r.active}
                        onChange={e => change(i, { active: e.target.checked })} />
                    </td>
                    <td className="py-2 pr-2">
                      <select aria-label={`Rule ${i + 1} kind`} disabled={!edit} className={`${fieldClass} !w-48`} value={r.kind}
                        onChange={e => change(i, { kind: e.target.value as ScoreRuleKind })}>
                        {ruleKinds.map(k => <option key={k.kind} value={k.kind}>{k.label}</option>)}
                      </select>
                    </td>
                    <td className="py-2 pr-2">
                      {ruleNeedsValue(r.kind) ? (
                        <input aria-label={`Rule ${i + 1} value`} disabled={!edit} maxLength={100} className={`${fieldClass} !w-44`}
                          placeholder={kind?.placeholder} title={kind?.hint} value={r.value} onChange={e => change(i, { value: e.target.value })} />
                      ) : <span className="text-muted">—</span>}
                    </td>
                    <td className="py-2 pr-2">
                      <input type="number" aria-label={`Rule ${i + 1} points`} disabled={!edit} min={-50} max={50}
                        className={`${fieldClass} !w-20`} value={r.points} onChange={e => change(i, { points: Number(e.target.value) })} />
                    </td>
                    <td className="py-2 pr-2">
                      <input aria-label={`Rule ${i + 1} label`} disabled={!edit} maxLength={60} className={`${fieldClass} !w-52`}
                        placeholder="Wants to sell" value={r.label} onChange={e => change(i, { label: e.target.value })} />
                    </td>
                    {edit && (
                      <td className="whitespace-nowrap py-2 text-label">
                        <button type="button" className="px-1 text-brand disabled:opacity-40" disabled={i === 0} onClick={() => move(i, -1)} aria-label={`Move rule ${i + 1} up`}>Up</button>
                        <button type="button" className="px-1 text-brand disabled:opacity-40" disabled={i === rules.length - 1} onClick={() => move(i, 1)} aria-label={`Move rule ${i + 1} down`}>Down</button>
                        <button type="button" className="px-1 text-bad" onClick={() => setRules(rs => rs.filter((_, j) => j !== i))}>Remove</button>
                      </td>
                    )}
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
        {edit && (
          <div className="mt-4 flex flex-wrap items-center gap-2 border-t border-line pt-4">
            <Button variant="quiet" disabled={rules.length >= 30} onClick={() => setRules(rs => [...rs, { ...blankRule }])}>Add rule</Button>
            <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save and rescore'}</Button>
            <Button variant="quiet" disabled={dirty || rescore.isPending} onClick={() => rescore.mutate()}>Rescore all open leads</Button>
            {done && <Chip tone="ok">{done}</Chip>}
          </div>
        )}
        {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
      </Card>
    </>
  )
}

const hours = Array.from({ length: 25 }, (_, h) => h)

function TextingHours({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ start: info.textingStartHour, end: info.textingEndHour })
  const save = useMutation({
    mutationFn: () => apiSend<WorkspaceInfo>('PUT', ws(info.slug, '/settings'), {
      defaultCountry: info.defaultCountry, routingMode: info.routingMode, textingStartHour: form.start, textingEndHour: form.end,
    }),
    onSuccess: data => { qc.setQueryData(['ws', info.slug], data); qc.invalidateQueries({ queryKey: ['audit', info.slug] }) },
  })
  const dirty = form.start !== info.textingStartHour || form.end !== info.textingEndHour
  const error = save.error as ApiError | null
  return (
    <Card title="Texting hours">
      <p className="mb-3 text-label text-muted">
        SMS, WhatsApp, Telegram and calls go out only in these hours, in each contact&apos;s own time zone. Outside them a message
        waits until the next start. Email has no quiet hours. Every message also needs consent on its channel, and an opt-out on
        any channel stops all of them.
      </p>
      <form className="flex flex-wrap items-end gap-3" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <Field label="From">
          <select disabled={!info.canManage} className={`${fieldClass} !w-36`} value={form.start} onChange={e => setForm(f => ({ ...f, start: Number(e.target.value) }))}>
            {hours.slice(0, 24).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
          </select>
        </Field>
        <Field label="Until">
          <select disabled={!info.canManage} className={`${fieldClass} !w-44`} value={form.end} onChange={e => setForm(f => ({ ...f, end: Number(e.target.value) }))}>
            {hours.slice(1).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
          </select>
        </Field>
        {info.canManage && <Button type="submit" disabled={!dirty || save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button>}
      </form>
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
    </Card>
  )
}
