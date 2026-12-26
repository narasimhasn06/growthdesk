import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend } from '../lib/api'
import { agentName, agentsPath, controlKey, runsKey, type AgentControlView, type AgentLevel } from '../lib/agents'
import { formatDateTime } from '../lib/format'
import { Button, Card, Chip, ErrorNote, SkeletonRows, fieldClass } from './ui'

const levels: Record<AgentLevel, string> = { alone: 'Acts alone', ask: 'Asks first', never: 'Only reads' }

/** Day 28: how far each agent may go, and the switch that stops them all. */
export function AgentControl({ slug }: { slug: string }) {
  const qc = useQueryClient()
  const control = useQuery({
    queryKey: controlKey(slug),
    queryFn: () => api<AgentControlView>(agentsPath(slug, '/control')),
    refetchInterval: 15_000,   // someone else may use the switch
  })
  const onSuccess = (view: AgentControlView) => {
    qc.setQueryData(controlKey(slug), view)
    return qc.invalidateQueries({ queryKey: runsKey(slug) })
  }
  const turn = useMutation({
    mutationFn: (what: 'stop' | 'start') => apiPost<AgentControlView>(agentsPath(slug, `/control/${what}`)), onSuccess,
  })
  const setLevel = useMutation({
    mutationFn: (x: { agent: string; level: AgentLevel }) =>
      apiSend<AgentControlView>('PUT', agentsPath(slug, `/control/levels/${x.agent}`), { level: x.level }),
    onSuccess,
  })
  const c = control.data
  const error = (turn.error ?? setLevel.error ?? (c ? null : control.error)) as Error | null
  return (
    <Card title="What the agents may do">
      {error && <div className="mb-3"><ErrorNote message={error.message} /></div>}
      {!c && !error && <SkeletonRows rows={2} />}
      {c && (
        <div className="space-y-4 text-sm">
          <div className={`flex flex-wrap items-center justify-between gap-3 rounded-lg p-3 ${c.stopped ? 'bg-bad-soft' : 'bg-sunken'}`}>
            <div role="status" className="min-w-0 flex-1 basis-60">
              <Chip tone={c.stopped ? 'bad' : 'ok'}>{c.stopped ? 'Stopped' : 'Switched on'}</Chip>
              <p className="mt-1">
                {c.stopped
                  ? `Stopped by ${c.stoppedBy}, ${formatDateTime(c.stoppedAt!)}. No agent reads, writes or sends anything here.`
                  : 'The switch ends the task that is running and blocks new ones. The team is told.'}
              </p>
            </div>
            {!c.stopped && c.canStop && (
              <Button variant="danger" disabled={turn.isPending} onClick={() => turn.mutate('stop')}>{turn.isPending ? 'Stopping…' : 'Stop all agents'}</Button>
            )}
            {c.stopped && c.canManage && (
              <Button disabled={turn.isPending} onClick={() => turn.mutate('start')}>{turn.isPending ? 'Starting…' : 'Start the agents'}</Button>
            )}
            {c.stopped && !c.canManage && <p className="text-muted">A manager can start them again.</p>}
          </div>
          <ul className="divide-y divide-line">
            {c.agents.map(a => (
              <li key={a.agent} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 py-2.5">
                <span className="min-w-0 flex-1 basis-60">
                  <span className="font-medium">{agentName(a.agent)}</span>
                  <span className="block text-label text-muted">{a.can}</span>
                </span>
                {c.canManage ? (
                  <select aria-label={`${agentName(a.agent)} level`} className={`${fieldClass} max-w-40`} value={a.level} disabled={setLevel.isPending}
                    onChange={e => setLevel.mutate({ agent: a.agent, level: e.target.value as AgentLevel })}>
                    {Object.entries(levels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
                  </select>
                ) : <Chip>{levels[a.level]}</Chip>}
              </li>
            ))}
          </ul>
          <p className="text-label text-muted">
            No level lets an agent write to a customer: a person approves every reply. The switch is for this agent team; the inbox's
            suggestions, the texter and the voice agent have their own settings.
          </p>
          {c.history.length > 0 && (
            <details>
              <summary className="cursor-pointer font-medium">Changes to these settings</summary>
              <ul className="mt-2 space-y-1">
                {c.history.map(h => (
                  <li key={h.at + h.what} className="flex flex-wrap gap-x-3"><span className="text-muted">{formatDateTime(h.at)}</span><span className="min-w-0 flex-1 basis-60 break-words">{h.who}: {h.what}</span></li>
                ))}
              </ul>
            </details>
          )}
        </div>
      )}
    </Card>
  )
}
