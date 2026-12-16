import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import {
  channelLabel, consentChannels, consentTone, hourLabel, outboundTone, verdictTone, ws,
  type ConsentChannel, type ConsentView, type OutboundMessage, type WorkspaceInfo,
} from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, ErrorNote, SkeletonRows, fieldClass } from './ui'

const zoneFromLabel = (from: string) =>
  from === 'contact' ? 'set on the contact' : from === 'workspace' ? "the workspace's zone" : `guessed from the ${from}`

/** Day 5: consent per channel, texting hours in the contact's zone, opt-out, and a test message through the outbox. */
export function ConsentCard({ info, contactId, hasEmail, hasPhone }: { info: WorkspaceInfo; contactId: string; hasEmail: boolean; hasPhone: boolean }) {
  const qc = useQueryClient()
  const key = ['consent', info.slug, contactId]
  const view = useQuery({ queryKey: key, queryFn: () => api<ConsentView>(ws(info.slug, `/contacts/${contactId}/consent`)) })
  const done = (data: ConsentView) => {
    qc.setQueryData(key, data)
    qc.invalidateQueries({ queryKey: ['contact', info.slug, contactId] })
    qc.invalidateQueries({ queryKey: ['contacts', info.slug] })
    qc.invalidateQueries({ queryKey: ['messages', info.slug, contactId] })
    qc.invalidateQueries({ queryKey: ['audit', info.slug] })
  }

  if (view.isLoading) return <Card title="Consent and texting hours"><SkeletonRows rows={3} /></Card>
  if (view.error) return <Card title="Consent and texting hours"><ErrorNote message={(view.error as Error).message} /></Card>
  const v = view.data!
  const local = v.localTime.replace('T', ' ')

  return (
    <Card title="Consent and texting hours">
      <div className="mb-4 flex flex-wrap items-center gap-2 text-sm">
        {v.optedOut
          ? <Chip tone="bad">Opted out {v.optedOutAt ? formatDateTime(v.optedOutAt) : ''}</Chip>
          : <Chip tone="ok">Not opted out</Chip>}
        <span className="text-muted">
          Their time: <b className="text-ink">{local.slice(11)}</b> ({v.timeZone}, {zoneFromLabel(v.zoneFrom)}) ·
          texting hours {hourLabel(v.textingStartHour)}–{hourLabel(v.textingEndHour)}
        </span>
        <Chip tone={v.inTextingHours ? 'ok' : 'warn'}>{v.inTextingHours ? 'Inside texting hours' : 'Outside texting hours'}</Chip>
      </div>

      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="text-left text-label text-muted">
            <tr><th className="py-2 pr-3">Channel</th><th className="py-2 pr-3">Consent</th><th className="py-2 pr-3">From</th>
              <th className="py-2 pr-3">A message now would be</th></tr>
          </thead>
          <tbody>
            {v.channels.map(c => (
              <tr key={c.channel} className="border-t border-line align-top">
                <td className="py-2 pr-3 font-medium">{channelLabel[c.channel]}</td>
                <td className="py-2 pr-3"><Chip tone={consentTone[c.status]}>{c.status === 'None' ? 'No consent' : c.status}</Chip></td>
                <td className="py-2 pr-3 text-muted">{c.source ? <>{c.source}<span className="block text-label">{c.at && formatDateTime(c.at)} · {c.by}</span></> : '—'}</td>
                <td className="py-2 pr-3"><Chip tone={verdictTone[c.sendNow]}>{c.sendNow}</Chip><span className="mt-1 block text-label text-muted">{c.sendReason}</span></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {info.canEdit && (
        <div className="mt-4 grid gap-4 border-t border-line pt-4 lg:grid-cols-2">
          <GrantForm info={info} contactId={contactId} view={v} hasEmail={hasEmail} hasPhone={hasPhone} onDone={done} />
          <div className="space-y-4">
            <OptOutForm info={info} contactId={contactId} disabled={v.optedOut} onDone={done} />
            <TimeZoneForm info={info} contactId={contactId} view={v} onDone={done} />
          </div>
        </div>
      )}

      <details className="mt-4 border-t border-line pt-3 text-sm">
        <summary className="cursor-pointer font-medium">Consent history ({v.history.length})</summary>
        {v.history.length === 0 ? <p className="mt-2 text-muted">Nothing recorded yet.</p> : (
          <ul className="mt-2 divide-y divide-line">
            {v.history.map(h => (
              <li key={h.id} className="flex flex-wrap gap-x-3 py-2">
                <span className="text-muted">{formatDateTime(h.at)}</span>
                <span className="font-medium">{channelLabel[h.channel]}</span>
                <Chip tone={consentTone[h.status]}>{h.status}</Chip>
                <span>{h.source}</span>
                <span className="text-muted">by {h.by}</span>
                {h.evidence && <span className="basis-full text-label text-muted">{h.evidence}</span>}
              </li>
            ))}
          </ul>
        )}
      </details>

      <Outbox info={info} contactId={contactId} />
    </Card>
  )
}

function GrantForm({ info, contactId, view, hasEmail, hasPhone, onDone }: {
  info: WorkspaceInfo; contactId: string; view: ConsentView; hasEmail: boolean; hasPhone: boolean; onDone: (v: ConsentView) => void
}) {
  const [channels, setChannels] = useState<ConsentChannel[]>([])
  const [source, setSource] = useState('')
  const [evidence, setEvidence] = useState('')
  const grant = useMutation({
    mutationFn: () => apiPost<ConsentView>(ws(info.slug, `/contacts/${contactId}/consent`), { channels, source, evidence: evidence || null }),
    onSuccess: v => { setChannels([]); setSource(''); setEvidence(''); onDone(v) },
  })
  const usable = (c: ConsentChannel) => c === 'Email' ? hasEmail : c === 'Telegram' ? true : hasPhone
  const locked = view.optedOut && !info.canManage
  const error = grant.error as ApiError | null
  return (
    <form className="space-y-3" onSubmit={e => { e.preventDefault(); grant.mutate() }}>
      <p className="text-sm font-medium">Record consent</p>
      {locked
        ? <p className="text-label text-muted">This person opted out. Only a workspace manager can record new consent, with evidence.</p>
        : (
          <>
            <fieldset className="flex flex-wrap gap-3 text-sm">
              <legend className="sr-only">Channels</legend>
              {consentChannels.map(c => (
                <label key={c} className={`flex items-center gap-1 ${usable(c) ? '' : 'opacity-50'}`}>
                  <input type="checkbox" disabled={!usable(c)} checked={channels.includes(c)}
                    onChange={e => setChannels(cs => e.target.checked ? [...cs, c] : cs.filter(x => x !== c))} />
                  {channelLabel[c]}
                </label>
              ))}
            </fieldset>
            <Field label="Where it came from" hint='For example "Verbal, on a call with Ben" or "Signed form at the viewing".'>
              <input required minLength={3} maxLength={80} className={fieldClass} value={source} onChange={e => setSource(e.target.value)} />
            </Field>
            <Field label={view.optedOut ? 'Evidence (required: they opted out before)' : 'Evidence (optional)'}>
              <input maxLength={300} required={view.optedOut} className={fieldClass} value={evidence} onChange={e => setEvidence(e.target.value)} />
            </Field>
            {error && <ErrorNote message={error.message} details={error.details} />}
            <Button type="submit" variant="quiet" disabled={channels.length === 0 || grant.isPending}>Record consent</Button>
          </>
        )}
    </form>
  )
}

function OptOutForm({ info, contactId, disabled, onDone }: { info: WorkspaceInfo; contactId: string; disabled: boolean; onDone: (v: ConsentView) => void }) {
  const [channel, setChannel] = useState<ConsentChannel>('Sms')
  const [source, setSource] = useState('')
  const optOut = useMutation({
    mutationFn: () => apiPost<ConsentView>(ws(info.slug, `/contacts/${contactId}/opt-out`), { channel, source: source || null }),
    onSuccess: v => { setSource(''); onDone(v) },
  })
  const error = optOut.error as ApiError | null
  return (
    <form className="space-y-3" onSubmit={e => { e.preventDefault(); optOut.mutate() }}>
      <p className="text-sm font-medium">Opt out</p>
      <p className="text-label text-muted">Stops every channel, and blocks any message still waiting.</p>
      <div className="flex flex-wrap items-end gap-2">
        <Field label="Asked on">
          <select className={`${fieldClass} !w-32`} value={channel} onChange={e => setChannel(e.target.value as ConsentChannel)}>
            {consentChannels.map(c => <option key={c} value={c}>{channelLabel[c]}</option>)}
          </select>
        </Field>
        <Field label="How">
          <input maxLength={80} placeholder="Replied STOP by SMS" className={`${fieldClass} !w-52`} value={source} onChange={e => setSource(e.target.value)} />
        </Field>
        <Button type="submit" variant="danger" disabled={optOut.isPending}>{disabled ? 'Record again' : 'Opt out'}</Button>
      </div>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </form>
  )
}

const commonZones = ['Europe/London', 'Europe/Dublin', 'Asia/Dubai', 'Asia/Riyadh', 'Asia/Kolkata', 'America/New_York',
  'America/Chicago', 'America/Denver', 'America/Los_Angeles', 'Australia/Sydney']

function TimeZoneForm({ info, contactId, view, onDone }: { info: WorkspaceInfo; contactId: string; view: ConsentView; onDone: (v: ConsentView) => void }) {
  const [zone, setZone] = useState(view.contactTimeZone ?? '')
  const save = useMutation({
    mutationFn: () => apiSend<ConsentView>('PUT', ws(info.slug, `/contacts/${contactId}/time-zone`), { timeZone: zone || null }),
    onSuccess: onDone,
  })
  const error = save.error as ApiError | null
  return (
    <form className="space-y-2" onSubmit={e => { e.preventDefault(); save.mutate() }}>
      <div className="flex flex-wrap items-end gap-2">
        <Field label="Their time zone" hint="Leave empty to guess from the phone number, else the workspace's zone.">
          <input list="gd-zones" maxLength={64} placeholder={`${view.timeZone} (guess)`} className={`${fieldClass} !w-56`}
            value={zone} onChange={e => setZone(e.target.value)} />
        </Field>
        <datalist id="gd-zones">{commonZones.map(z => <option key={z} value={z} />)}</datalist>
        <Button type="submit" variant="quiet" disabled={(view.contactTimeZone ?? '') === zone || save.isPending}>Save zone</Button>
      </div>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </form>
  )
}

function Outbox({ info, contactId }: { info: WorkspaceInfo; contactId: string }) {
  const qc = useQueryClient()
  const key = ['messages', info.slug, contactId]
  const list = useQuery({
    queryKey: key, queryFn: () => api<OutboundMessage[]>(ws(info.slug, `/contacts/${contactId}/messages`)),
    refetchInterval: q => (q.state.data?.some(m => m.status === 'Queued') ? 10_000 : false),
  })
  const [form, setForm] = useState({ channel: 'Sms' as ConsentChannel, body: '' })
  const queue = useMutation({
    mutationFn: () => apiPost<OutboundMessage>(ws(info.slug, `/contacts/${contactId}/messages`), form),
    onSuccess: () => { setForm(f => ({ ...f, body: '' })); qc.invalidateQueries({ queryKey: key }) },
  })
  const error = queue.error as ApiError | null
  return (
    <div className="mt-4 border-t border-line pt-3">
      <p className="text-sm font-medium">Messages</p>
      <p className="mb-2 text-label text-muted">Every message goes through the same check: consent, the 24-hour reply window and texting hours. Live sending is off on the demo, so only the owner's test addresses get real messages.</p>
      {info.canEdit && (
        <form className="mb-3 flex flex-wrap items-end gap-2" onSubmit={e => { e.preventDefault(); queue.mutate() }}>
          <Field label="Channel">
            <select className={`${fieldClass} !w-32`} value={form.channel} onChange={e => setForm(f => ({ ...f, channel: e.target.value as ConsentChannel }))}>
              {consentChannels.map(c => <option key={c} value={c}>{channelLabel[c]}</option>)}
            </select>
          </Field>
          <Field label="Message">
            <input required maxLength={1000} className={`${fieldClass} min-w-64`} placeholder="Hi, just checking in about your enquiry."
              value={form.body} onChange={e => setForm(f => ({ ...f, body: e.target.value }))} />
          </Field>
          <Button type="submit" variant="quiet" disabled={queue.isPending}>Send test message</Button>
        </form>
      )}
      {error && <div className="mb-2"><ErrorNote message={error.message} details={error.details} /></div>}
      {list.data && list.data.length === 0 && <p className="text-sm text-muted">No messages yet.</p>}
      <ul className="divide-y divide-line text-sm">
        {list.data?.map(m => (
          <li key={m.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 py-2">
            <Chip tone={outboundTone[m.status]}>{m.status}</Chip>
            <span className="font-medium">{channelLabel[m.channel]}</span>
            <span className="min-w-0 flex-1 truncate">{m.body}</span>
            <span className="text-label text-muted">{formatDateTime(m.createdAt)} · {m.createdBy}</span>
            {m.outcome && <span className="basis-full text-label text-muted">{m.outcome}</span>}
          </li>
        ))}
      </ul>
    </div>
  )
}
