import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { formatDateTime, type Tone } from '../lib/format'
import { useAuth } from '../lib/session'
import type { AlertHistoryRow, AlertRecipient, AlertSettings } from '../lib/types'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function SettingsPage() {
  const { user } = useAuth()
  if (!user?.roles.includes('Admin'))
    return (
      <section>
        <PageHeader title="Settings" />
        <EmptyState title="Settings are for admins" hint="Ask an admin to change alert emails and thresholds." />
      </section>
    )
  return <AdminSettings />
}

function AdminSettings() {
  const settings = useQuery({ queryKey: ['alert-settings'], queryFn: () => api<AlertSettings>('/api/notifications/settings') })
  return (
    <section className="max-w-3xl space-y-5">
      <PageHeader title="Settings" subtitle="Who gets alert emails, and when" />
      {settings.error && <ErrorNote message={(settings.error as Error).message} />}
      {settings.isLoading && <SkeletonRows rows={3} />}
      {settings.data && <SettingsForm saved={settings.data} />}
      <Recipients />
      <History />
    </section>
  )
}

function Toggle({ label, hint, checked, onChange }: { label: string; hint: string; checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <label className="flex items-start gap-3">
      <input type="checkbox" className="mt-1 size-4 accent-brand" checked={checked} onChange={e => onChange(e.target.checked)} />
      <span>
        <span className="font-medium">{label}</span>
        <span className="block text-sm text-muted">{hint}</span>
      </span>
    </label>
  )
}

function NumberField({ label, value, onChange }: { label: string; value: number; onChange: (v: number) => void }) {
  return (
    <label className="inline-flex items-center gap-2 text-sm">
      {label}
      <input type="number" min={0} className={`${fieldClass} !w-24`} value={value} onChange={e => onChange(Number(e.target.value))} />
    </label>
  )
}

function SettingsForm({ saved }: { saved: AlertSettings }) {
  const qc = useQueryClient()
  const [form, setForm] = useState(saved)
  const save = useMutation({
    mutationFn: () => apiSend<AlertSettings>('PUT', '/api/notifications/settings', form),
    onSuccess: data => {
      qc.setQueryData(['alert-settings'], data)
      setForm(data)
    },
  })
  const set = <K extends keyof AlertSettings>(key: K, value: AlertSettings[K]) => setForm(f => ({ ...f, [key]: value }))
  const dirty = JSON.stringify(form) !== JSON.stringify(saved)
  const error = save.error as ApiError | null

  return (
    <Card title="Alert emails">
      <div className="space-y-4">
        <Toggle label="Send alert emails" checked={form.enabled} onChange={v => set('enabled', v)}
          hint="Master switch. When off, nothing is emailed; errors are still logged." />
        <Toggle label="System errors" checked={form.errorAlerts} onChange={v => set('errorAlerts', v)}
          hint="Email when any service logs an error. One email covers every new error type." />
        <div className="pl-7"><NumberField label="At most one email per error type every (minutes)" value={form.throttleMinutes} onChange={v => set('throttleMinutes', v)} /></div>
        <Toggle label="AI approval queue backing up" checked={form.queueAlerts} onChange={v => set('queueAlerts', v)}
          hint="Day 8: email when too many AI-suggested replies wait for approval, or one has waited too long. At most one an hour." />
        <div className="flex flex-wrap gap-4 pl-7">
          <NumberField label="More than (replies)" value={form.queueMaxItems} onChange={v => set('queueMaxItems', v)} />
          <NumberField label="Or the oldest waits (hours)" value={form.queueMaxHours} onChange={v => set('queueMaxHours', v)} />
        </div>
        {error && <ErrorNote message={error.message} details={error.details} />}
        <div className="flex items-center gap-3">
          <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save changes'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-sm text-ok">Saved. Takes effect on the next check, within a minute.</span>}
        </div>
      </div>
    </Card>
  )
}

function Recipients() {
  const qc = useQueryClient()
  const [email, setEmail] = useState('')
  const list = useQuery({ queryKey: ['alert-recipients'], queryFn: () => api<AlertRecipient[]>('/api/notifications/recipients') })
  const refresh = () => qc.invalidateQueries({ queryKey: ['alert-recipients'] })
  const add = useMutation({
    mutationFn: () => apiPost<AlertRecipient>('/api/notifications/recipients', { email }),
    onSuccess: () => { setEmail(''); return refresh() },
  })
  const toggle = useMutation({
    mutationFn: (r: AlertRecipient) => apiSend<AlertRecipient>('PUT', `/api/notifications/recipients/${r.id}`, { enabled: !r.enabled }),
    onSuccess: refresh,
  })
  const remove = useMutation({
    mutationFn: (r: AlertRecipient) => apiSend<{ id: number }>('DELETE', `/api/notifications/recipients/${r.id}`),
    onSuccess: refresh,
  })
  const test = useMutation({
    mutationFn: () => apiPost<{ sentTo: number }>('/api/notifications/test-email'),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['alert-history'] }),
  })
  const error = (add.error ?? toggle.error ?? remove.error ?? test.error ?? list.error) as ApiError | null

  return (
    <Card title="Recipients">
      <form className="flex flex-wrap gap-2" onSubmit={e => { e.preventDefault(); add.mutate() }}>
        <input type="email" required aria-label="Email address" placeholder="name@example.com" className={`${fieldClass} min-w-0 flex-1`}
          value={email} onChange={e => setEmail(e.target.value)} />
        <Button type="submit" disabled={add.isPending}>Add</Button>
      </form>

      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
      {list.isLoading && <div className="mt-3"><SkeletonRows rows={2} /></div>}
      {list.data?.length === 0 && <p className="mt-3 text-sm text-muted">No recipients yet. Alert emails need at least one.</p>}

      <ul className="mt-3 divide-y divide-line">
        {list.data?.map(r => (
          <li key={r.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <span className={`break-all ${r.enabled ? '' : 'text-muted line-through'}`}>{r.email}</span>
            <span className="flex items-center gap-2">
              <Button variant="quiet" className="!min-h-9" onClick={() => toggle.mutate(r)}>{r.enabled ? 'Pause' : 'Resume'}</Button>
              <Button variant="quiet" className="!min-h-9" onClick={() => remove.mutate(r)}>Remove</Button>
            </span>
          </li>
        ))}
      </ul>

      <div className="mt-4 flex flex-wrap items-center gap-3">
        <Button variant="quiet" disabled={test.isPending} onClick={() => test.mutate()}>{test.isPending ? 'Sending…' : 'Send a test email'}</Button>
        {test.data && <span role="status" className="text-sm text-ok">Sent to {test.data.sentTo} recipient{test.data.sentTo === 1 ? '' : 's'}.</span>}
      </div>
    </Card>
  )
}

const resultTone = (r: string): Tone => (r === 'Sent' ? 'ok' : r === 'Failed' ? 'bad' : 'warn')

function History() {
  const history = useQuery({
    queryKey: ['alert-history'],
    queryFn: () => api<AlertHistoryRow[]>('/api/notifications/history'),
    refetchInterval: 30_000,
  })
  return (
    <Card title="Recent alerts">
      {history.isLoading && <SkeletonRows rows={3} />}
      {history.data?.length === 0 && <p className="text-sm text-muted">No alerts yet.</p>}
      <ul className="divide-y divide-line">
        {history.data?.map(h => (
          <li key={h.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
            <span className="min-w-0">
              <span className="block break-words font-medium">{h.subject}</span>
              <span className="text-muted">{formatDateTime(h.at)} · {h.kind} · {h.recipients} recipient{h.recipients === 1 ? '' : 's'}</span>
            </span>
            <Chip tone={resultTone(h.result)}>{h.result}</Chip>
          </li>
        ))}
      </ul>
    </Card>
  )
}