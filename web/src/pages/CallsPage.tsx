import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime, formatPhone } from '../lib/format'
import {
  callLength, draftLabel, scoreTone,
  type CallDetail, type CallListSent, type CallListView, type CallSummaryRow,
} from '../lib/calls'
import { hourLabel } from '../lib/bookings'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'

export default function CallsPage() {
  return <WorkspaceGate>{info => <Calls key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 14: who to call today, and what each voice-agent call was about. */
function Calls({ info }: { info: WorkspaceInfo }) {
  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title="Calls" subtitle="Today's call list, most urgent first, and a summary of every call the voice agent took" />
      <CallList info={info} />
      <RecentCalls info={info} />
    </section>
  )
}

function CallList({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const q = useQuery({ queryKey: ['calls', info.slug, 'list'], queryFn: () => api<CallListView>(ws(info.slug, '/call-list?take=15')) })
  const send = useMutation({
    mutationFn: () => apiPost<CallListSent>(ws(info.slug, '/call-list/send')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['calls', info.slug, 'list'] }),
  })
  const save = useMutation({
    mutationFn: (body: { enabled?: boolean; hour?: number }) => apiSend<CallListView>('PUT', ws(info.slug, '/call-list/settings'), body),
    onSuccess: data => qc.setQueryData(['calls', info.slug, 'list'], data),
  })
  const v = q.data
  const error = (send.error ?? save.error) as ApiError | null
  return (
    <Card title="Today's call list">
      {q.isLoading && <SkeletonRows rows={3} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {v && (
        <div className="space-y-4 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            <Chip tone={v.enabled ? 'ok' : 'neutral'}>{v.enabled ? `Sent at ${hourLabel(v.hour)} (${v.timeZone})` : 'Morning email off'}</Chip>
            {v.sentOn && <Chip>Last sent {v.sentOn}</Chip>}
            <Chip tone={v.webhookSecretSet ? 'ok' : 'warn'}>{v.webhookSecretSet ? 'Call summaries on' : 'No post-call webhook secret'}</Chip>
            {info.canManage && (
              <span className="ml-auto flex flex-wrap items-center gap-2">
                <label className="flex items-center gap-1.5">
                  <input type="checkbox" className="size-4 accent-brand" checked={v.enabled} disabled={save.isPending}
                    onChange={e => save.mutate({ enabled: e.target.checked })} />
                  Email each morning
                </label>
                <select aria-label="Send at" className="rounded-lg border border-line bg-surface px-2 py-1" value={v.hour} disabled={save.isPending}
                  onChange={e => save.mutate({ hour: Number(e.target.value) })}>
                  {[5, 6, 7, 8, 9, 10, 11, 12].map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
                </select>
                <Button variant="quiet" disabled={send.isPending} onClick={() => send.mutate()}>{send.isPending ? 'Sending…' : 'Send now'}</Button>
              </span>
            )}
          </div>
          {send.data && (
            <p role="status" className="text-ok">
              Sent {send.data.rows} {send.data.rows === 1 ? 'person' : 'people'}: email {send.data.email.toLowerCase()}, Telegram {send.data.telegram.toLowerCase()}.
            </p>
          )}
          {error && <ErrorNote message={error.message} details={error.details} />}
          {v.rows.length === 0 ? <EmptyState title="Nobody is waiting for a call" hint="Calls the voice agent couldn't finish, missed calls, hot leads and tomorrow's valuations appear here." /> : (
            <ol className="divide-y divide-line">
              {v.rows.map((r, i) => (
                <li key={r.contactId} className="flex flex-wrap items-start gap-3 py-3">
                  <span className="w-6 pt-0.5 text-right font-mono text-muted">{i + 1}</span>
                  <div className="min-w-0 flex-1 space-y-1">
                    <p className="flex flex-wrap items-center gap-2">
                      <Link to={`/contacts/${r.contactId}`} className="font-medium text-brand hover:underline">{r.name}</Link>
                      {r.phone && <span className="text-muted">{formatPhone(r.phone)}</span>}
                      {r.timeframe && <Chip tone="info">{r.timeframe}</Chip>}
                    </p>
                    <ul className="text-muted">{r.reasons.map(x => <li key={x}>{x}</li>)}</ul>
                    {r.note && <p className="text-label text-muted">{r.note}</p>}
                  </div>
                  <Chip tone={scoreTone(r.score)}>{r.score}</Chip>
                </li>
              ))}
            </ol>
          )}
          <p className="text-label text-muted">
            Score: a call back owed (40), a missed call (35), a lead the AI texter handed over (35), a hot lead (30), a qualified lead
            or a valuation in the next day and a half (20), a warm lead (15); plus how soon they want to move, how much they've been
            in touch this week, and anything from the last day. Someone leaves the list once the team replies, approves the follow-up,
            or presses Done.
          </p>
        </div>
      )}
    </Card>
  )
}

function RecentCalls({ info }: { info: WorkspaceInfo }) {
  const [waiting, setWaiting] = useState(false)
  const q = useQuery({
    queryKey: ['calls', info.slug, 'recent', waiting],
    queryFn: () => api<CallSummaryRow[]>(ws(info.slug, `/calls?days=14${waiting ? '&waiting=true' : ''}`)),
    refetchInterval: 30_000,
  })
  return (
    <Card title="Recent calls">
      <div className="mb-3 flex flex-wrap gap-2 text-sm">
        <Button variant={waiting ? 'quiet' : 'primary'} onClick={() => setWaiting(false)}>All, last 14 days</Button>
        <Button variant={waiting ? 'primary' : 'quiet'} onClick={() => setWaiting(true)}>Waiting for us</Button>
      </div>
      {q.isLoading && <SkeletonRows rows={3} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data?.length === 0 && <EmptyState title={waiting ? 'Nobody is waiting' : 'No calls in the last 14 days'} />}
      {q.data && q.data.length > 0 && <AiCostLine rows={q.data} />}
      {q.data && q.data.length > 0 && <ul className="divide-y divide-line">{q.data.map(c => <CallItem key={c.id} c={c} info={info} />)}</ul>}
    </Card>
  )
}

/** Day 15: an estimate from list prices per million tokens, shown to 4 decimal places (a call costs a fraction of a cent). */
const usd = (n: number | null | undefined) => n == null ? '—' : n < 0.0001 && n > 0 ? '< $0.0001' : `$${n.toFixed(4)}`

/** Day 15: what the AI summaries of the calls shown cost, on average and in total. */
function AiCostLine({ rows }: { rows: CallSummaryRow[] }) {
  const priced = rows.filter(r => r.aiCostUsd != null)
  if (priced.length === 0) return null
  const total = priced.reduce((s, r) => s + (r.aiCostUsd ?? 0), 0)
  const tokens = priced.reduce((s, r) => s + (r.aiTokens ?? 0), 0)
  return (
    <p className="mb-2 text-label text-muted">
      AI cost of these summaries: {usd(total)} for {priced.length} call{priced.length === 1 ? '' : 's'} · about {usd(total / priced.length)} and {Math.round(tokens / priced.length).toLocaleString()} tokens a call (estimate from list prices)
    </p>
  )
}

function CallItem({ c, info }: { c: CallSummaryRow; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [open, setOpen] = useState(false)
  const detail = useQuery({
    queryKey: ['calls', info.slug, 'detail', c.id], enabled: open,
    queryFn: () => api<CallDetail>(ws(info.slug, `/calls/${c.id}`)),
  })
  const done = useMutation({
    mutationFn: () => apiPost<CallSummaryRow>(ws(info.slug, `/calls/${c.id}/done`)),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['calls', info.slug] }),
  })
  const voice = c.agent != null
  // a sent follow-up counts as dealt with, the same way the call list sees it; Mark done stays for the call back
  const sent = c.draftStatus === 'Approved' || c.draftStatus === 'Edited'
  const owed = c.followUp && !c.followedUpAt
  const waiting = owed && !sent
  const draft = draftLabel(c.draftStatus, c.draftChannel)
  return (
    <li className="space-y-1.5 py-3 text-sm">
      <p className="flex flex-wrap items-center gap-2">
        <Chip tone={c.outcome === 'Missed' ? 'warn' : voice ? 'info' : 'ok'}>
          {c.outcome === 'Missed' ? 'Missed call' : voice ? 'Voice agent' : 'Answered'}
        </Chip>
        {c.contactId
          ? <Link to={`/contacts/${c.contactId}`} className="font-medium text-brand hover:underline">{c.contactName || formatPhone(c.from)}</Link>
          : <span className="font-medium">{c.contactName ?? 'Caller gave no number'}</span>}
        <span className="text-muted">{formatDateTime(c.at)}{c.durationSeconds != null && ` · ${callLength(c.durationSeconds)}`}</span>
        {c.title && <span className="text-muted">· {c.title}</span>}
        {c.interest && <Chip tone={c.interest === 'High' ? 'ok' : 'neutral'}>{c.interest} interest</Chip>}
        {waiting && <Chip tone="warn">Waiting for us</Chip>}
        {c.followedUpAt && <Chip>Done{c.followedUpBy ? ` by ${c.followedUpBy}` : ''}</Chip>}
      </p>
      {c.summary && <p>{c.summary}</p>}
      {c.reason && <p className="text-muted">{c.reason}{c.textBack ? ` · Text-back: ${c.textBack}` : ''}</p>}
      {c.actions.length > 0 && <ul className="list-disc pl-5 text-muted">{c.actions.map(a => <li key={a}>{a}</li>)}</ul>}
      <p className="flex flex-wrap items-center gap-3 text-label text-muted">
        {draft && <Link to="/ai" className="font-medium text-brand hover:underline">{draft}</Link>}
        {c.timeframe && <span>Timeframe: {c.timeframe}</span>}
        {c.analysedBy && <span title={c.analysisNote ?? undefined}>Summary by {c.analysedBy === 'ai' ? 'AI' : 'rules'}{c.analysedBy !== 'ai' && c.analysisNote ? `: ${c.analysisNote}` : ''}</span>}
        {c.aiTokens != null && <span>AI: {c.aiTokens.toLocaleString()} tokens · {usd(c.aiCostUsd)}</span>}
        {voice && <button className="font-medium text-brand hover:underline" onClick={() => setOpen(o => !o)}>{open ? 'Hide transcript' : 'Transcript'}</button>}
        {owed && info.canEdit && (
          <button className="font-medium text-brand hover:underline" disabled={done.isPending} onClick={() => done.mutate()}>
            {done.isPending ? 'Saving…' : 'Mark done'}
          </button>
        )}
      </p>
      {done.error && <ErrorNote message={(done.error as Error).message} />}
      {open && (
        <div className="rounded-lg bg-sunken p-3">
          {detail.isLoading && <SkeletonRows rows={2} />}
          {detail.error && <ErrorNote message={(detail.error as Error).message} />}
          {detail.data && (detail.data.transcript
            ? <pre className="whitespace-pre-wrap font-sans text-label">{detail.data.transcript}</pre>
            : <p className="text-label text-muted">No transcript yet: it arrives with ElevenLabs' post-call webhook.</p>)}
        </div>
      )}
    </li>
  )
}
