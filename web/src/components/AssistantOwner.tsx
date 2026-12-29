import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { addDays, dayLabel, hourLabel } from '../lib/bookings'
import {
  briefingStatus, reportDays, voiceChip, type FinanceReport, type FinanceSettings, type FinanceView, type VoiceTaskRow, type VoiceTasksView,
} from '../lib/assistant'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows } from './ui'

const linkClass = 'font-medium text-brand hover:underline'

/** Day 32: the weekly finance report from Zoho Books. Managers only. */
export function FinanceCard({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const key = ['finance', info.slug]
  const path = ws(info.slug, '/assistant/finance')
  const q = useQuery({ queryKey: key, queryFn: () => api<FinanceView>(path), refetchInterval: 60_000 })
  const save = useMutation({
    mutationFn: (body: Partial<FinanceSettings>) => apiSend<FinanceSettings>('PUT', path, body),
    onSuccess: () => qc.invalidateQueries({ queryKey: key }),
  })
  const send = useMutation({ mutationFn: () => apiPost<FinanceReport>(`${path}/send`), onSuccess: () => qc.invalidateQueries({ queryKey: key }) })
  const error = (save.error ?? send.error) as ApiError | null
  const select = 'rounded-lg border border-line bg-surface px-2 py-1'
  const v = q.data
  return (
    <Card title="Weekly finance report">
      <div className="space-y-3 text-sm">
        {q.isLoading && <SkeletonRows rows={2} />}
        {q.error && <ErrorNote message={(q.error as Error).message} />}
        {v && !v.connected && <EmptyState title="No books are connected" hint="Zoho Books is connected on the server, for one workspace." />}
        {v?.connected && (
          <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
            <span className="flex flex-wrap items-center gap-2">
              <label className="flex items-center gap-1.5">
                <input type="checkbox" className="size-4 accent-brand" checked={v.settings.enabled} disabled={save.isPending}
                  onChange={e => save.mutate({ enabled: e.target.checked })} />
                Finance report every
              </label>
              <select aria-label="Report day" className={select} value={v.settings.day} disabled={save.isPending} onChange={e => save.mutate({ day: Number(e.target.value) })}>
                {reportDays.map(([d, name]) => <option key={d} value={d}>{name}</option>)}
              </select>
              at
              <select aria-label="Report hour" className={select} value={v.settings.hour} disabled={save.isPending} onChange={e => save.mutate({ hour: Number(e.target.value) })}>
                {Array.from({ length: 16 }, (_, i) => i + 5).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
              </select>
            </span>
            <Button variant="quiet" className="ml-auto" disabled={send.isPending} onClick={() => send.mutate()}>{send.isPending ? 'Reading the books…' : 'Send report now'}</Button>
          </div>
        )}
        {error && <ErrorNote message={error.message} details={error.details} />}
        {v?.last && <LastReport r={v.last} />}
        {v?.connected && <p className="text-label text-muted">About the last whole week, Monday to Sunday, read from Zoho Books. No AI writes in it. Customers' names are in the email, not on Telegram.</p>}
      </div>
    </Card>
  )
}

function LastReport({ r }: { r: FinanceReport }) {
  const [open, setOpen] = useState(false)
  const status = briefingStatus[r.status]
  return (
    <div className="space-y-2">
      <p className="flex flex-wrap items-center gap-2">
        <Chip tone={status.tone}>{status.label}</Chip>
        <span>{dayLabel(r.weekStart)} to {dayLabel(addDays(r.weekStart, 6))}</span>
        <span className="text-muted">{formatDateTime(r.sentAt ?? r.claimedAt)} your time · {r.by === 'Schedule' ? 'by itself' : `by ${r.by}`}{r.attempts > 1 && ` · try ${r.attempts}`}</span>
      </p>
      {r.opening && <p>{r.opening}</p>}
      {r.result && <p className={r.status === 'Failed' ? 'text-bad' : 'text-label text-muted'}>{r.result}</p>}
      {r.body && <button className={linkClass} onClick={() => setOpen(o => !o)}>{open ? 'Hide the report' : 'Show the report'}</button>}
      {open && <pre className="overflow-x-auto whitespace-pre-wrap break-words rounded-lg bg-sunken p-3 font-sans text-label">{r.body}</pre>}
    </div>
  )
}

/** Day 32: voice notes to the GrowthDesk bot that became Asana tasks. Managers only. */
export function VoiceCard({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({ queryKey: ['voice-tasks', info.slug], queryFn: () => api<VoiceTasksView>(ws(info.slug, '/assistant/voice')), refetchInterval: 20_000 })
  const v = q.data
  return (
    <Card title="Voice notes to Asana">
      <div className="space-y-3 text-sm">
        {q.isLoading && <SkeletonRows rows={2} />}
        {q.error && <ErrorNote message={(q.error as Error).message} />}
        {v && !v.connected && <EmptyState title="Asana isn't connected" hint="It is connected on the server, for one workspace." />}
        {v?.connected && v.items.length === 0 && <EmptyState title="No voice notes yet" hint="Send one to the GrowthDesk bot in Telegram, up to 3 minutes: “Remind me to call the surveyor on Friday.”" />}
        {v && v.items.length > 0 && <ul className="divide-y divide-line">{v.items.map(t => <VoiceItem key={t.id} t={t} />)}</ul>}
        {v?.connected && <p className="text-label text-muted">The recording isn't kept: Gemini writes down what is said, and only that text stays here. Only managers see it.</p>}
      </div>
    </Card>
  )
}

function VoiceItem({ t }: { t: VoiceTaskRow }) {
  const chip = voiceChip[t.status]
  return (
    <li className="flex flex-wrap items-start gap-3 py-2.5">
      <div className="min-w-0 flex-1 basis-56 space-y-0.5 break-words">
        <p className="font-medium">
          {t.url?.startsWith('https://') ? <a href={t.url} target="_blank" rel="noreferrer" className="text-brand hover:underline">{t.title}</a> : t.title ?? 'Voice note'}
          {t.dueOn && <span className="font-normal text-muted"> · due {dayLabel(t.dueOn)}</span>}
        </p>
        {t.transcript && <p className="text-muted">“{t.transcript}”</p>}
        {t.note && <p className="text-label text-muted">{t.note}</p>}
        <p className="text-label text-muted">{t.by} · {formatDateTime(t.spokenAt)} your time · {t.seconds} s</p>
      </div>
      <Chip tone={chip.tone}>{chip.label}</Chip>
    </li>
  )
}
