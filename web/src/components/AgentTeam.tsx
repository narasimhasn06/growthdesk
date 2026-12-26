import { useId, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { api, apiPost, type ApiError } from '../lib/api'
import { agentsPath, agentName, type AgentResult, type AgentsStatus, type TeamRun, type TeamRunRow } from '../lib/agents'
import { formatDateTime, type Tone } from '../lib/format'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from './ui'

const EXAMPLES = [
  'Who needs an answer first this morning, and why?',
  'Write a short report on the last 7 days.',
  'Weekly report, and who is waiting in the inbox?',
]
const tones: Record<string, Tone> = { Running: 'info', Done: 'ok', Failed: 'bad', Interrupted: 'warn' }
const actionTones: Record<string, Tone> = { Decided: 'info', 'Held back': 'warn', Failed: 'bad', Finished: 'ok', Passed: 'ok' }
const checks = {
  Passed: { tone: 'ok', text: 'Checked' }, Corrected: { tone: 'warn', text: 'Checked, parts held back' },
  Unchecked: { tone: 'warn', text: 'Not checked' },
} as const
const runsKey = (slug: string) => ['agents', slug, 'runs']
const cost = (usd: number) => (usd > 0 ? `about $${usd.toFixed(6)}` : 'no AI cost')

/** Day 26: a task for the agent team, what came out, and the log of everything each agent did. */
export function AgentTeam({ slug, status }: { slug: string; status: AgentsStatus }) {
  const qc = useQueryClient()
  const field = useId()
  const [task, setTask] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const runs = useQuery({
    queryKey: runsKey(slug),
    queryFn: () => api<TeamRunRow[]>(agentsPath(slug, '/runs')),
    enabled: status.knowledge,
    refetchInterval: q => (q.state.data?.some(r => r.status === 'Running') ? 3000 : false),
  })
  const start = useMutation({
    mutationFn: (t: string) => apiPost<{ id: string }>(agentsPath(slug, '/runs'), { task: t }),
    onSuccess: r => { setOpen(r.id); return qc.invalidateQueries({ queryKey: runsKey(slug) }) },
  })
  if (!status.knowledge) return null   // the runs live in the same database; the knowledge base card says it is missing
  const busy = start.isPending || !!runs.data?.some(r => r.status === 'Running')
  const shown = open ?? runs.data?.[0]?.id ?? null
  const error = start.error as ApiError | null

  return (
    <div className="space-y-4">
      {status.canAsk && (
        <Card title="Give the team a task">
          <form className="space-y-3" onSubmit={e => { e.preventDefault(); start.mutate(task.trim()) }}>
            <div>
              <label htmlFor={field} className="mb-1 block text-label font-medium">Task</label>
              <textarea id={field} className={`${fieldClass} min-h-20`} dir="auto" maxLength={500} value={task}
                placeholder={EXAMPLES[0]} onChange={e => setTask(e.target.value)} />
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <Button disabled={busy || task.trim().length < 5}>{busy ? 'Working…' : 'Start'}</Button>
              {EXAMPLES.map(x => (
                <button key={x} type="button" className="rounded-full border border-line px-3 py-1.5 text-label hover:bg-sunken" onClick={() => setTask(x)}>{x}</button>
              ))}
            </div>
          </form>
          <p className="mt-3 text-label text-muted">
            The manager hands the task to the triage, research and reporting agents. They only read: nothing is sent or changed.
            A second model compares what they write with the facts before you see it.
            Customers' names, emails and phone numbers are taken out of messages before they go to the AI.
          </p>
          {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
        </Card>
      )}
      {shown && <Run key={shown} slug={slug} id={shown} />}
      <Card title="Earlier tasks">
        {runs.error && <ErrorNote message={(runs.error as Error).message} />}
        {runs.isLoading && <SkeletonRows rows={2} />}
        {runs.data?.length === 0 && (
          <EmptyState title="No tasks yet" hint={status.canAsk ? 'Give the team one above.' : 'A manager or seat can give the team a task.'} />
        )}
        {!!runs.data?.length && (
          <ul className="divide-y divide-line">
            {runs.data.map(r => (
              <li key={r.id}>
                <button className="flex w-full flex-wrap items-center justify-between gap-2 py-2.5 text-left text-sm hover:text-brand"
                  aria-current={r.id === shown} onClick={() => setOpen(r.id)}>
                  <span dir="auto" className={`min-w-0 flex-1 basis-60 ${r.id === shown ? 'font-medium' : ''}`}>{r.task}</span>
                  <span className="text-label text-muted">{formatDateTime(r.startedAt)} · {r.startedBy}</span>
                  <Chip tone={tones[r.status]}>{r.status}</Chip>
                </button>
              </li>
            ))}
          </ul>
        )}
      </Card>
    </div>
  )
}

function Run({ slug, id }: { slug: string; id: string }) {
  const run = useQuery({
    queryKey: [...runsKey(slug), id],
    queryFn: () => api<TeamRun>(agentsPath(slug, `/runs/${id}`)),
    refetchInterval: q => (!q.state.data || q.state.data.status === 'Running' ? 2000 : false),
  })
  const r = run.data
  if (!r) return <Card title="Result">{run.error ? <ErrorNote message={(run.error as Error).message} /> : <SkeletonRows rows={3} />}</Card>
  return (
    <Card title="Result">
      <section aria-label="Result" className="space-y-4 text-sm">
        <div className="flex flex-wrap items-start justify-between gap-2">
          <p dir="auto" className="min-w-0 flex-1 basis-60 font-medium">{r.task}</p>
          <span role="status" className="flex flex-wrap gap-1.5">
            {r.checked && <Chip tone={checks[r.checked].tone}>{checks[r.checked].text}</Chip>}
            <Chip tone={tones[r.status]}>{r.status}</Chip>
          </span>
        </div>
        {(r.answer || r.note) && (
          <div className="space-y-2 rounded-lg bg-sunken p-3">
            {r.answer && <p dir="auto" className="whitespace-pre-line">{r.answer}</p>}
            {r.note && <p dir="auto">{r.note}</p>}
          </div>
        )}
        {r.results.map((x, i) => <Found key={i} slug={slug} result={x} alone={r.results.length === 1} />)}
        <details open={r.status === 'Running' || undefined}>
          <summary className="cursor-pointer font-medium">What each agent did ({r.steps.length} {r.steps.length === 1 ? 'step' : 'steps'}, {cost(r.costUsd)})</summary>
          <ol className="mt-3 space-y-2">
            {r.steps.map((s, i) => (
              <li key={i} className="flex flex-wrap items-baseline gap-x-2 gap-y-1">
                <span className="w-20 shrink-0 font-medium">{agentName(s.agent)}</span>
                <Chip tone={actionTones[s.action] ?? 'neutral'}>{s.action}</Chip>
                <span dir="auto" className="min-w-0 flex-1 basis-60 break-words">{s.detail}</span>
                <span className="text-label text-muted">
                  {[s.inputTokens > 0 && `${s.inputTokens} in, ${s.outputTokens} out`, s.ms > 0 && `${(s.ms / 1000).toFixed(1)} s`].filter(Boolean).join(' · ')}
                </span>
              </li>
            ))}
          </ol>
        </details>
      </section>
    </Card>
  )
}

/** What one specialist handed back. When it is the only one, its text already stands above as the answer. */
function Found({ slug, result: x, alone }: { slug: string; result: AgentResult; alone: boolean }) {
  return (
    <div className="space-y-2">
      <h3 className="font-semibold">{agentName(x.agent)}</h3>
      {!alone && !x.failed && !x.note && !(x.agent === 'research' && x.sources?.length === 0) && <p dir="auto" className="whitespace-pre-line">{x.text}</p>}
      {!alone && (x.note || (x.agent === 'research' && x.sources?.length === 0)) && <p dir="auto" className="text-muted">{x.note ?? x.text}</p>}
      {!!x.items?.length && (
        <ol className="divide-y divide-line rounded-lg border border-line">
          {x.items.map((c, n) => (
            <li key={c.conversationId} className="flex flex-wrap gap-x-3 gap-y-1 px-3 py-2">
              <span className="w-5 text-muted">{n + 1}</span>
              <span className="min-w-0 flex-1 basis-60">
                <Link to={`/inbox/${slug}/${c.conversationId}`} dir="auto" className="font-medium text-brand hover:underline">{c.name}</Link>
                <span className="text-muted"> · {c.channel}</span>
                <span dir="auto" className="block text-label text-muted">{c.why}</span>
              </span>
              <span dir="auto" className="min-w-0 flex-1 basis-60">{c.next}</span>
            </li>
          ))}
        </ol>
      )}
      {!!x.facts?.length && (
        <dl className="grid gap-x-6 rounded-lg border border-line px-3 py-1 sm:grid-cols-2">
          {x.facts.map(f => (
            <div key={f.label} className="flex flex-wrap justify-between gap-x-3 py-1.5">
              <dt className="text-muted">{f.label}</dt>
              <dd>{f.value}</dd>
            </div>
          ))}
        </dl>
      )}
      {x.sources?.map(s => (
        <blockquote key={s.documentId + s.heading + s.text.slice(0, 40)} className="border-l-2 border-line pl-3">
          <p dir="auto" className="text-label font-medium text-muted">{s.title}{s.heading && ` › ${s.heading}`}</p>
          <p dir="auto" className="mt-1 whitespace-pre-line">{s.text}</p>
        </blockquote>
      ))}
    </div>
  )
}
