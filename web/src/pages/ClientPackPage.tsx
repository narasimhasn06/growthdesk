import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { PackCosts } from '../components/packs/PackCosts'
import { PackHandover } from '../components/packs/PackHandover'
import { PackQuestions } from '../components/packs/PackQuestions'
import { PackReport } from '../components/packs/PackReport'
import { PackStacks } from '../components/packs/PackStacks'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { Button, ErrorNote, LinkButton, PageHeader, SkeletonRows } from '../components/ui'
import { api, apiDelete } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { packKey, packsKey, type PackView } from '../lib/packs'

const tabs = [['questions', 'Questions'], ['stacks', 'Comparison'], ['costs', 'Costs'], ['handover', 'Handover'], ['report', 'Report']] as const

/** Day 37: one client pack. The answers drive the other four tabs. */
export default function ClientPackPage() {
  const { id } = useParams()
  return <WorkspaceGate>{info => <Pack key={`${info.slug}-${id}`} info={info} id={id!} />}</WorkspaceGate>
}

function Pack({ info, id }: { info: WorkspaceInfo; id: string }) {
  const [sp, setSp] = useSearchParams()
  const tab = tabs.find(([key]) => key === sp.get('tab'))?.[0] ?? 'questions'
  const q = useQuery({ queryKey: packKey(info.slug, id), queryFn: () => api<PackView>(ws(info.slug, `/client-packs/${id}`)) })
  const v = q.data
  if (!v) return q.isLoading ? <SkeletonRows rows={6} /> : (
    <div className="max-w-prose space-y-3"><ErrorNote message={(q.error as Error | null)?.message ?? 'The client pack could not be loaded.'} /><LinkButton to="/client-packs">All client packs</LinkButton></div>
  )
  return (
    <section className="max-w-6xl space-y-5">
      <div className="no-print space-y-5">
        <div>
          <Link to="/client-packs" className="text-sm text-muted hover:underline">← All client packs</Link>
          <PageHeader title={v.pack.client} subtitle={`${v.pack.answered} of ${v.pack.questions} answers · ${v.choice ? v.choice.name : 'no stack chosen yet'} · ${v.pack.done} of ${v.pack.items} handover items`}
            actions={info.canManage && <DeletePack info={info} id={id} />} />
        </div>
        <div role="tablist" aria-label="Client pack" className="flex gap-1 overflow-x-auto overflow-y-hidden border-b border-line">
          {tabs.map(([key, label]) => (
            <button key={key} role="tab" aria-selected={tab === key} onClick={() => setSp(key === 'questions' ? {} : { tab: key }, { replace: true })}
              className={`shrink-0 border-b-2 px-3 py-2 text-sm font-medium ${tab === key ? 'border-brand text-brand' : 'border-transparent text-muted hover:text-ink'}`}>{label}</button>
          ))}
        </div>
      </div>
      {tab === 'questions' ? <PackQuestions v={v} info={info} /> : tab === 'stacks' ? <PackStacks v={v} info={info} />
        : tab === 'costs' ? <PackCosts v={v} /> : tab === 'handover' ? <PackHandover v={v} info={info} /> : <PackReport v={v} />}
    </section>
  )
}

function DeletePack({ info, id }: { info: WorkspaceInfo; id: string }) {
  const qc = useQueryClient()
  const go = useNavigate()
  const [sure, setSure] = useState(false)
  const del = useMutation({
    mutationFn: () => apiDelete(ws(info.slug, `/client-packs/${id}`)),
    onSuccess: async () => { await go('/client-packs'); qc.removeQueries({ queryKey: packKey(info.slug, id) }); await qc.invalidateQueries({ queryKey: packsKey(info.slug), exact: true }) },
  })
  if (!sure) return <Button variant="quiet" onClick={() => setSure(true)}>Delete pack</Button>
  return (
    <div className="flex flex-wrap items-center gap-2 text-sm">
      <span>Delete it with all answers?</span>
      <Button variant="danger" disabled={del.isPending} onClick={() => del.mutate()}>Delete it</Button>
      <Button variant="quiet" onClick={() => setSure(false)}>Keep it</Button>
      {del.error && <ErrorNote message={del.error.message} />}
    </div>
  )
}
