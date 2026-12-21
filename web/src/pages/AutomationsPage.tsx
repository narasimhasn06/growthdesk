import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { outcomeTone, platformTone, type AutomationFlow, type AutomationTestResult, type AutomationsOverview } from '../lib/automations'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'

export default function AutomationsPage() {
  return <WorkspaceGate>{info => <Automations key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 23: the flows that run through n8n, Zapier or Make. GrowthDesk speaks plain signed HTTP, so a flow moves between
 *  platforms by changing a URL; a manager can send a test to see it arrive. */
function Automations({ info }: { info: WorkspaceInfo }) {
  const overview = useQuery({
    queryKey: ['automations', info.slug],
    queryFn: () => api<AutomationsOverview>(ws(info.slug, '/automations')),
  })
  const o = overview.data
  return (
    <section className="space-y-4">
      <PageHeader title="Automations" subtitle="Leads in, alerts and access changes out, through n8n, Zapier or Make" />
      {overview.isLoading && <SkeletonRows rows={3} />}
      {overview.error && <ErrorNote message={(overview.error as Error).message} />}
      {o && (
        <>
          <div className="grid gap-4 lg:grid-cols-3">
            {o.flows.map(f => <FlowCard key={f.key} flow={f} info={info} o={o} />)}
          </div>
          <Card title="API sources (leads from Zapier, Make or n8n)">
            {o.sources.length === 0 ? (
              <EmptyState title="No API sources yet" hint="Add one on the Intake page (kind: API); its key goes in the platform's request." />
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full text-left text-sm">
                  <thead className="text-label text-muted"><tr>
                    <th className={th}>Source</th><th className={th}>Key</th><th className={th}>Leads</th><th className={th}>Last lead</th>
                  </tr></thead>
                  <tbody>
                    {o.sources.map(s => (
                      <tr key={s.id} className="border-t border-line">
                        <td className={td}>{s.name}{!s.active && <span className="ml-2"><Chip>Off</Chip></span>}</td>
                        <td className={td}><code className="text-label">{s.keyPrefix}…</code></td>
                        <td className={td}>{s.receivedCount}</td>
                        <td className={td}>{s.lastReceivedAt ? formatDateTime(s.lastReceivedAt) : <span className="text-muted">none yet</span>}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="mt-3 text-label text-muted">Make or turn off keys on the <Link to="/intake" className="text-brand hover:underline">Intake</Link> page.</p>
          </Card>
        </>
      )}
    </section>
  )
}

function FlowCard({ flow, info, o }: { flow: AutomationFlow; info: WorkspaceInfo; o: AutomationsOverview }) {
  const [result, setResult] = useState<AutomationTestResult | null>(null)
  const test = useMutation({
    mutationFn: () => apiPost<AutomationTestResult>(ws(info.slug, '/automations/test'), { flow: flow.key }),
    onSuccess: setResult,
  })
  return (
    <Card title={flow.name}>
      <div className="flex flex-wrap gap-2 text-sm">
        <Chip tone={flow.direction === 'in' ? 'info' : 'neutral'}>{flow.direction === 'in' ? 'Into GrowthDesk' : 'Out of GrowthDesk'}</Chip>
        {flow.key !== 'intake' && <Chip tone={platformTone(flow.platform)}>{flow.platform ?? 'Not set up'}</Chip>}
        {flow.key !== 'intake' && flow.platform && <Chip tone={flow.ready ? 'ok' : 'warn'}>{flow.ready ? 'Ready' : 'Key missing'}</Chip>}
      </div>
      <p className="mt-3 text-sm">{flow.what}</p>
      {flow.key === 'intake' ? (
        <div className="mt-3 space-y-1 text-sm">
          <p className="text-label text-muted">POST to</p>
          <CopyText text={o.hookUrl.startsWith('/') ? `${window.location.origin}${o.hookUrl}` : o.hookUrl} />
          <p className="text-label text-muted">with the source's key in the <code>{o.keyHeader}</code> header</p>
        </div>
      ) : (
        <p className="mt-3 text-label text-muted">
          {flow.target ? <>Sends to <code>{flow.target}</code>. </> : null}Set in {flow.setting}.
        </p>
      )}
      {flow.key !== 'intake' && info.canManage && (
        <div className="mt-3 space-y-2">
          <Button variant="quiet" disabled={test.isPending} onClick={() => test.mutate()}>
            {test.isPending ? 'Sending…' : 'Send a test'}
          </Button>
          {test.error && <ErrorNote message={(test.error as ApiError).message} />}
          {result && <p className="text-sm"><Chip tone={outcomeTone(result.outcome)}>{result.outcome}</Chip> <span className="text-muted">{result.detail}</span></p>}
        </div>
      )}
    </Card>
  )
}

function CopyText({ text }: { text: string }) {
  const [copied, setCopied] = useState(false)
  const copy = async () => {
    await navigator.clipboard.writeText(text)
    setCopied(true)
    setTimeout(() => setCopied(false), 2000)
  }
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <code className="break-all rounded bg-sunken px-2 py-1 text-label">{text}</code>
      <button className="text-label font-medium text-brand hover:underline" onClick={copy}>{copied ? 'Copied' : 'Copy'}</button>
    </span>
  )
}
