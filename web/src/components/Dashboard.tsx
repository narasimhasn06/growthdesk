import { scoreTone } from '../lib/calls'
import { useEffect, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { api } from '../lib/api'
import { money, ws, type WorkspaceInfo } from '../lib/crm'
import { duration, pct, type Dashboard as Data } from '../lib/journeys'
import { Card, Chip, ErrorNote, SkeletonRows } from './ui'

const periods = [7, 30, 90] as const

/** Day 9: dashboard v1 for the chosen workspace. A seat's numbers cover only its own leads and contacts. */
export function Dashboard({ info }: { info: WorkspaceInfo }) {
  const [days, setDays] = useState<number>(30)
  const q = useQuery({
    queryKey: ['dashboard', info.slug, days], queryFn: () => api<Data>(ws(info.slug, `/dashboard?days=${days}`)), refetchInterval: 60_000,
  })
  return (
    <section className="space-y-4" aria-labelledby="dash-title">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 id="dash-title" className="text-lg font-semibold tracking-tight">{info.name}: last {days} days</h2>
          <p className="text-sm text-muted">{info.myRole === 'Seat' ? 'Your own leads and contacts.' : 'Everything in this workspace.'}</p>
        </div>
        <div role="group" aria-label="Period" className="inline-flex rounded-lg border border-line p-0.5">
          {periods.map(p => (
            <button key={p} onClick={() => setDays(p)} aria-pressed={days === p}
              className={`rounded-md px-3 py-1 text-sm ${days === p ? 'bg-brand text-on-brand' : 'text-muted hover:bg-sunken'}`}>{p} days</button>
          ))}
        </div>
      </div>
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.isLoading && <SkeletonRows rows={4} />}
      {q.data && <Body d={q.data} />}
    </section>
  )
}

function Tile({ label, value, note }: { label: string; value: string; note?: string }) {
  return (
    <div className="rounded-card border border-line bg-surface p-4 shadow-sm">
      <p className="text-label text-muted">{label}</p>
      <p className="mt-1 text-2xl font-semibold tabular-nums tracking-tight">{value}</p>
      {note && <p className="mt-1 text-label text-muted">{note}</p>}
    </div>
  )
}

/** A labelled horizontal bar; the bars in one list share a scale. */
function Bar({ label, value, max, right }: { label: string; value: number; max: number; right: string }) {
  return (
    <li className="grid grid-cols-[minmax(6rem,10rem)_1fr_auto] items-center gap-3 text-sm">
      <span className="truncate" title={label}>{label}</span>
      <span className="h-2.5 rounded-full bg-sunken" aria-hidden>
        <span className="block h-2.5 rounded-full bg-brand" style={{ width: `${max === 0 ? 0 : Math.max(2, (100 * value) / max)}%` }} />
      </span>
      <span className="tabular-nums text-muted">{right}</span>
    </li>
  )
}

/** Day 11: the time since a waiting lead arrived, counted up every second. */
function Waiting({ since }: { since: string }) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])
  const s = Math.max(0, Math.floor((now - new Date(since).getTime()) / 1000))
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60
  const text = h > 0 ? `${h}h ${String(m).padStart(2, '0')}m` : `${m}:${String(sec).padStart(2, '0')}`
  const tone = s < 300 ? 'text-ok' : s < 3600 ? 'text-warn' : 'text-bad'
  return <span className={`font-mono tabular-nums ${tone}`} aria-label={`Waiting ${text}`}>{text}</span>
}

function Body({ d }: { d: Data }) {
  const s = d.speed
  const peak = Math.max(1, ...d.leads.byDay.map(x => x.count))
  const sourceMax = Math.max(0, ...d.leads.bySource.map(x => x.count))
  return (
    <>
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <Tile label="New leads" value={String(d.leads.new)} note={`${d.leads.hot} hot · ${d.leads.warm} warm · ${d.leads.cool} cool open now`} />
        <Tile label="Speed to lead (median)" value={duration(s.medianSeconds)}
          note={s.measured === 0 ? 'No new lead has had a message yet' : `${pct(s.within5Min, s.measured)} within 5 minutes · ${pct(s.automatic, s.measured)} by a journey`} />
        <Tile label="Won" value={String(d.outcomes.won)} note={`${money(d.outcomes.wonValue, d.currency)} · ${d.outcomes.lost} lost`} />
        <Tile label="Win rate" value={d.outcomes.winRate == null ? '—' : `${d.outcomes.winRate}%`} note="Of leads closed in this period" />
      </div>

      <div className="grid gap-4 lg:grid-cols-2">
        <Card title="New leads waiting for a first message">
          {d.waiting.length === 0
            ? <p className="text-sm text-muted">Every new lead of the last three days has had a message.</p>
            : (
              <ul className="divide-y divide-line">
                {d.waiting.map(w => (
                  <li key={w.leadId} className="flex items-center justify-between gap-3 py-2 text-sm">
                    <span className="min-w-0">
                      <Link to={`/leads/${w.leadId}`} className="font-medium text-brand hover:underline">{w.contactName || w.title}</Link>
                      <span className="block truncate text-label text-muted">{w.title} · {w.source}</span>
                    </span>
                    <Waiting since={w.createdAt} />
                  </li>
                ))}
              </ul>
            )}
          <p className="mt-2 text-label text-muted">Green under 5 minutes, amber under an hour. A speed-to-lead journey usually answers within a minute.</p>
        </Card>
        <Card title="Today's call list">
          {d.callList.length === 0 ? <p className="text-sm text-muted">Nobody is waiting for a call.</p> : (
            <ol className="divide-y divide-line">
              {d.callList.map(r => (
                <li key={r.contactId} className="flex items-center justify-between gap-3 py-2 text-sm">
                  <span className="min-w-0">
                    <Link to={`/contacts/${r.contactId}`} className="font-medium text-brand hover:underline">{r.name}</Link>
                    <span className="block truncate text-label text-muted">{r.reasons[0]}{r.timeframe ? ` · ${r.timeframe}` : ''}</span>
                  </span>
                  <Chip tone={scoreTone(r.score)}>{r.score}</Chip>
                </li>
              ))}
            </ol>
          )}
          <p className="mt-2 text-sm"><Link to="/calls" className="font-medium text-brand hover:underline">Full list and call summaries</Link></p>
        </Card>
        <Card title="AI texter">
          {!d.texter.enabled ? <p className="text-sm text-muted">Off for this workspace. A manager can switch it on from the AI page.</p> : (
            <>
              <div className="flex flex-wrap gap-2">
                <Chip tone="info">{d.texter.asking} being asked now</Chip>
                <Chip tone="ok">{d.texter.qualified} qualified</Chip>
                <Chip tone={d.texter.handedOver > 0 ? 'warn' : 'neutral'}>{d.texter.handedOver} handed to a person</Chip>
              </div>
              <p className="mt-3 text-sm text-muted">New leads from forms and ads are asked when, what budget and where, by text. <Link to="/ai" className="font-medium text-brand hover:underline">Texter settings</Link></p>
            </>
          )}
        </Card>
      </div>

      <div className="grid gap-4 lg:grid-cols-2">
        <Card title="New leads per day">
          <div className="flex h-28 items-end gap-px" role="img"
            aria-label={`New leads per day, ${d.leads.byDay.length} days, highest ${peak}`}>
            {d.leads.byDay.map(x => (
              <div key={x.date} className="flex-1 rounded-t-sm bg-brand/80" title={`${x.date}: ${x.count}`}
                style={{ height: `${x.count === 0 ? 2 : (100 * x.count) / peak}%`, opacity: x.count === 0 ? 0.25 : 1 }} />
            ))}
          </div>
          <p className="mt-2 flex justify-between text-label text-muted">
            <span>{d.leads.byDay[0]?.date}</span><span>{d.leads.byDay.at(-1)?.date}</span>
          </p>
        </Card>
        <Card title="Where new leads came from">
          {d.leads.bySource.length === 0 ? <p className="text-sm text-muted">No new leads in this period.</p> : (
            <ul className="space-y-2">
              {d.leads.bySource.slice(0, 8).map(r => <Bar key={r.label} label={r.label} value={r.count} max={sourceMax} right={String(r.count)} />)}
            </ul>
          )}
        </Card>
      </div>

      <Card title="Open leads by stage">
        <div className="grid gap-5 md:grid-cols-2">
          {d.pipelines.map(p => {
            const open = p.stages.filter(st => st.kind === 'Open')
            const max = Math.max(0, ...open.map(st => st.count))
            return (
              <div key={p.pipelineId}>
                <p className="mb-2 text-sm font-medium">{p.pipeline}</p>
                <ul className="space-y-2">
                  {open.map(st => <Bar key={st.stageId} label={st.stage} value={st.count} max={max}
                    right={`${st.count}${st.value > 0 ? ` · ${money(st.value, d.currency)}` : ''}`} />)}
                </ul>
              </div>
            )
          })}
        </div>
      </Card>

      <div className="grid gap-4 lg:grid-cols-2">
        <Card title="Inbox">
          <div className="flex flex-wrap gap-2">
            <Chip tone="info">{d.inbox.open} open threads</Chip>
            <Chip tone={d.inbox.unread > 0 ? 'warn' : 'neutral'}>{d.inbox.unread} unread</Chip>
            <Chip tone={d.inbox.needsHuman > 0 ? 'bad' : 'neutral'}>{d.inbox.needsHuman} need a person</Chip>
            <Chip tone={d.inbox.pendingDrafts > 0 ? 'info' : 'neutral'}>{d.inbox.pendingDrafts} AI drafts waiting</Chip>
            <Chip tone={d.calls.missed > 0 ? 'warn' : 'neutral'}>{d.calls.missed} missed calls · {d.calls.textedBack} texted back</Chip>
            <Chip tone="info">{d.bookings.upcoming} upcoming bookings · {d.bookings.byVoice} by voice agent</Chip>
          </div>
          <p className="mt-3 text-sm text-muted">{d.inbox.inbound} messages in, {d.inbox.outbound} out in this period. <Link to="/inbox" className="font-medium text-brand hover:underline">Open the inbox</Link> · <Link to="/bookings" className="font-medium text-brand hover:underline">Bookings</Link></p>
        </Card>
        <Card title="Journeys">
          <div className="flex flex-wrap gap-2">
            <Chip tone="info">{d.journeys.activeJourneys} switched on</Chip>
            <Chip>{d.journeys.inProgress} people in progress</Chip>
            <Chip tone="ok">{d.journeys.queued} messages queued</Chip>
            <Chip tone="warn">{d.journeys.deferred} waiting for texting hours</Chip>
            <Chip tone={d.journeys.blocked > 0 ? 'bad' : 'neutral'}>{d.journeys.blocked} blocked by consent</Chip>
            <Chip>{d.journeys.notified} team alerts</Chip>
          </div>
          <p className="mt-3 text-sm"><Link to="/journeys" className="font-medium text-brand hover:underline">Open journeys</Link></p>
        </Card>
      </div>
    </>
  )
}
