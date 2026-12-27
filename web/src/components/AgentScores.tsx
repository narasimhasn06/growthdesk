import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import { agentName, agentsPath, runsKey, type AgentScore, type AgentScores, type PromptChange, type ReplyScore } from '../lib/agents'
import { formatDate } from '../lib/format'
import { Card, Chip, ErrorNote, SkeletonRows, fieldClass } from './ui'

/** Day 29: what became of the agents' work, and how each prompt scored before and after a change. */
export function AgentScoresCard({ slug }: { slug: string }) {
  const [days, setDays] = useState(30)
  const scores = useQuery({
    queryKey: [...runsKey(slug), 'scores', days],   // under the runs, so a new task or a decision refreshes it
    queryFn: () => api<AgentScores>(agentsPath(slug, `/scores?days=${days}`)),
    refetchInterval: 60_000,   // a task takes about a minute
    placeholderData: before => before,
  })
  const s = scores.data
  return (
    <Card title="How the agents are doing">
      <div className="space-y-5 text-sm">
        <label className="flex flex-wrap items-center gap-2 text-label font-medium">
          Period
          <select className={`${fieldClass} max-w-40`} value={days} onChange={e => setDays(Number(e.target.value))}>
            <option value={7}>Last 7 days</option>
            <option value={30}>Last 30 days</option>
          </select>
        </label>
        {scores.error && <ErrorNote message={(scores.error as Error).message} />}
        {!s && !scores.error && <SkeletonRows rows={4} />}
        {s && (
          <>
            <Replies s={s} />
            <Work s={s} />
            <Prompts changes={s.prompts} />
          </>
        )}
      </div>
    </Card>
  )
}

const head = 'px-3 py-2 text-label font-medium text-muted'
const cell = 'px-3 py-2 text-right tabular-nums'

/** Suggested replies: used by the team, answered by the customer, and the bookings and sales that followed. */
function Replies({ s }: { s: AgentScores }) {
  const money = (n: number) => `${s.currency} ${n.toLocaleString('en-GB', { maximumFractionDigits: 0 })}`
  const rows: [string, (r: ReplyScore) => string][] = [
    ['Written', r => `${r.written}`],
    ['Held back by the checker', r => `${r.heldBack}`],
    ['Sent as written', r => `${r.asWritten}`],
    ['Sent after an edit', r => `${r.edited}`],
    ['Turned down', r => `${r.rejected}`],
    ['Replaced by something newer', r => `${r.replaced}`],
    ['Still waiting for a yes', r => `${r.waiting}`],
    ['Used, of those judged', r => (r.usedPercent === null ? 'Too few yet' : `${r.usedPercent}%`)],
    ['The customer answered', r => `${r.answered} of ${r.sent}`],
    ['Bookings after it', r => `${r.bookings}`],
    ['Sales after it', r => (r.won ? `${r.won}, ${money(r.wonValue)}` : '0')],
  ]
  return (
    <div>
      <h3 className="mb-2 font-semibold">Suggested replies: from written to sold</h3>
      <div className="overflow-x-auto rounded-lg border border-line">
        <table className="w-full">
          <thead>
            <tr className="border-b border-line">
              <th scope="col" className={`${head} text-left`}>What happened</th>
              <th scope="col" className={`${head} text-right`}>Asked for by triage</th>
              <th scope="col" className={`${head} text-right`}>By the inbox AI itself</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-line">
            {rows.map(([name, value]) => (
              <tr key={name}>
                <th scope="row" className="px-3 py-2 text-left font-normal">{name}</th>
                <td className={cell}>{value(s.replies.triage)}</td>
                <td className={cell}>{value(s.replies.inbox)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="mt-2 text-label text-muted">
        An answer, a booking or a sale counts once, for the last AI reply sent to that customer in the {s.creditDays} days before it.
        It came after the reply; that doesn't prove it came because of it. A percentage is shown from {s.few} judged replies on.
      </p>
    </div>
  )
}

/** The tasks each agent worked on, and what people decided about what it wanted to do. */
function Work({ s }: { s: AgentScores }) {
  const columns: [string, (a: AgentScore) => string][] = [
    ['Tasks', a => `${a.tasks}`],
    ['With a failure', a => `${a.failed}`],
    ['Text held back', a => `${a.heldBack}`],
    ['Did alone', a => (a.agent === 'manager' ? '–' : `${a.alone}`)],
    ['Approved', a => (a.agent === 'manager' ? '–' : `${a.approved}${a.approvedPercent === null ? '' : ` (${a.approvedPercent}%)`}`)],
    ['Declined', a => (a.agent === 'manager' ? '–' : `${a.declined}`)],
    ['AI cost', a => `$${a.costUsd.toFixed(4)}`],
  ]
  return (
    <div>
      <h3 className="mb-2 font-semibold">Each agent's work</h3>
      <div className="overflow-x-auto rounded-lg border border-line">
        <table className="w-full">
          <thead>
            <tr className="border-b border-line">
              <th scope="col" className={`${head} text-left`}>Agent</th>
              {columns.map(([name]) => <th key={name} scope="col" className={`${head} text-right`}>{name}</th>)}
            </tr>
          </thead>
          <tbody className="divide-y divide-line">
            {s.agents.map(a => (
              <tr key={a.agent}>
                <th scope="row" className="px-3 py-2 text-left font-medium">{agentName(a.agent)}</th>
                {columns.map(([name, value]) => <td key={name} className={cell}>{value(a)}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="mt-2 text-label text-muted">The checker's own calls cost ${s.checkerCostUsd.toFixed(4)}.</p>
    </div>
  )
}

/** The log of prompt changes. CI refuses a prompt that was changed and not measured. */
function Prompts({ changes }: { changes: PromptChange[] }) {
  return (
    <div>
      <h3 className="mb-1 font-semibold">Changes to the prompts</h3>
      <p className="mb-2 text-label text-muted">
        Each agent's instructions are scored from 0 to 100 on a fixed set of made-up cases, before and after every change.
      </p>
      {changes.length === 0 && <p className="text-muted">Nothing measured yet.</p>}
      {changes.length > 0 && (
        <ul className="divide-y divide-line rounded-lg border border-line px-3">
          {changes.map((c, i) => (
            <li key={i} className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 py-2">
              <span className="min-w-0 flex-1 basis-60 break-words">
                <span className="font-medium">{agentName(c.prompt)}:</span> {c.what}
                {c.accepted && <span className="block text-label text-muted">Accepted, {c.accepted}</span>}
              </span>
              <span className="text-label text-muted">{formatDate(c.date)} · {c.model}</span>
              <Chip tone={c.before === null ? 'neutral' : c.after > c.before ? 'ok' : c.after < c.before ? 'warn' : 'neutral'}>
                {c.before === null ? `${c.after}` : `${c.before} → ${c.after}`}
              </Chip>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
