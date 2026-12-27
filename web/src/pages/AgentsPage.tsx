import type { ReactNode } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { api, apiPost } from '../lib/api'
import { agentsPath, type AgentsStatus, type AgentsTestResult } from '../lib/agents'
import type { WorkspaceInfo } from '../lib/crm'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { AgentControl } from '../components/AgentControl'
import { AgentScoresCard } from '../components/AgentScores'
import { AgentTeam } from '../components/AgentTeam'
import { ClaudeCard } from '../components/ClaudeCard'
import { KnowledgeBase } from '../components/KnowledgeBase'
import { Button, Card, Chip, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'

export default function AgentsPage() {
  return <WorkspaceGate>{info => <Agents key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 24: the Python service the AI agent team runs in. It answers for the signed-in user's own workspaces only. */
function Agents({ info }: { info: WorkspaceInfo }) {
  const status = useQuery({
    queryKey: ['agents', info.slug, 'status'],
    queryFn: () => api<AgentsStatus>(agentsPath(info.slug, '/status')),
  })
  const test = useMutation({ mutationFn: () => apiPost<AgentsTestResult>(agentsPath(info.slug, '/test')) })
  const s = status.data
  return (
    <section className="max-w-5xl space-y-4">
      <PageHeader title="AI agents" subtitle="A manager, three specialists and a checker, and the documents they answer from" />
      {status.isLoading && (
        <div className="space-y-2">
          <SkeletonRows rows={2} />
          <p className="text-sm text-muted">After a quiet spell the service can take about a minute to wake up.</p>
        </div>
      )}
      {status.error && (
        <div className="space-y-3">
          <ErrorNote message={(status.error as Error).message} />
          <Button variant="quiet" disabled={status.isFetching} onClick={() => status.refetch()}>
            {status.isFetching ? 'Trying…' : 'Try again'}
          </Button>
        </div>
      )}
      {s && (
        <div className="grid gap-4 md:grid-cols-2">
          <Card title="Agents service">
            <dl className="space-y-2 text-sm">
              <Row name="Service"><Chip tone="ok">Connected</Chip></Row>
              <Row name="Python">{s.python}</Row>
              <Row name="Your role here">{s.myRole}</Row>
              <Row name="AI"><Chip tone={s.ai.on ? 'ok' : 'warn'}>{s.ai.on ? `${s.ai.provider} · ${s.ai.model}` : 'Off'}</Chip></Row>
              {s.ai.on && <Row name="Checker"><Chip tone={s.ai.checker ? 'ok' : 'warn'}>{s.ai.checker || 'Switched off'}</Chip></Row>}
            </dl>
          </Card>
          <Card title="AI test">
            <p className="text-sm">One small call with a fixed question. Only the business name and industry are sent, no customer data.</p>
            {s.canManage ? (
              <div className="mt-3 space-y-3">
                <Button variant="quiet" disabled={!s.ai.on || test.isPending} onClick={() => test.mutate()}>
                  {test.isPending ? 'Asking…' : 'Run the AI test'}
                </Button>
                {!s.ai.on && <p className="text-label text-muted">Set AI_PROVIDER and its key to turn AI on.</p>}
                {test.error && <ErrorNote message={(test.error as Error).message} />}
                {test.data && !test.isPending && (
                  <div className="rounded-lg bg-sunken p-3 text-sm" role="status">
                    <p>{test.data.text}</p>
                    <p className="mt-2 text-label text-muted">
                      {test.data.inputTokens} tokens in, {test.data.outputTokens} out · about ${test.data.costUsd.toFixed(6)} · {(test.data.ms / 1000).toFixed(1)} s
                    </p>
                  </div>
                )}
              </div>
            ) : (
              <p className="mt-3 text-sm text-muted">A workspace manager can run it.</p>
            )}
          </Card>
        </div>
      )}
      {s?.knowledge && <AgentControl slug={info.slug} />}
      {s && <AgentTeam slug={info.slug} status={s} />}
      {s?.knowledge && <AgentScoresCard slug={info.slug} />}
      {s && <KnowledgeBase slug={info.slug} status={s} />}
      <ClaudeCard />
    </section>
  )
}

function Row({ name, children }: { name: string; children: ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-2">
      <dt className="text-muted">{name}</dt>
      <dd>{children}</dd>
    </div>
  )
}
