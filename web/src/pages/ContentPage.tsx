import { useState } from 'react'
import { useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { addDays, dayLabel, hourLabel } from '../lib/bookings'
import { contentChip, type ContentPost, type ContentView } from '../lib/content'
import { ClipVideos } from '../components/ClipVideos'
import { ContentPostPanel } from '../components/ContentPostPanel'
import { ContentSetup } from '../components/ContentSetup'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'

export default function ContentPage() {
  return <WorkspaceGate>{info => <ContentTabs key={info.slug} info={info} />}</WorkspaceGate>
}

const tabs = [['calendar', 'Calendar'], ['clips', 'Short clips']] as const

function ContentTabs({ info }: { info: WorkspaceInfo }) {
  const [sp, setSp] = useSearchParams()
  const tab = sp.get('tab') === 'clips' ? 'clips' : 'calendar'
  return (
    <section className="max-w-7xl space-y-5">
      <PageHeader title="Content" subtitle={tab === 'clips'
        ? 'Short clips from a long video, chosen by the AI and approved by a person. They are cut on your own computer, and GrowthDesk posts nothing itself'
        : `Posts and video scripts for a week, written by the AI and approved by a person. GrowthDesk posts nothing itself · times in ${info.timeZone}`} />
      <div role="tablist" aria-label="Content" className="flex gap-1 border-b border-line">
        {tabs.map(([key, label]) => (
          <button key={key} role="tab" aria-selected={tab === key} onClick={() => setSp(key === 'clips' ? { tab: key } : {}, { replace: true })}
            className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${tab === key ? 'border-brand text-brand' : 'border-transparent text-muted hover:text-ink'}`}>{label}</button>
        ))}
      </div>
      {tab === 'clips' ? <ClipVideos info={info} /> : <Content info={info} />}
    </section>
  )
}

/** Day 33: the content calendar, a week at a time. GrowthDesk writes and keeps the posts; a person puts them in the channel. */
function Content({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [week, setWeek] = useState<string | null>(null)   // null: the week it is now in the workspace
  const [open, setOpen] = useState<string | null>(null)
  const q = useQuery({
    queryKey: ['content', info.slug, week], queryFn: () => api<ContentView>(ws(info.slug, `/content${week ? `?week=${week}` : ''}`)),
    refetchInterval: query => query.state.data?.posts.some(p => p.status === 'Waiting') ? 3_000 : 60_000,
  })
  const plan = useMutation({
    mutationFn: (monday: string) => apiPost<{ added: number }>(ws(info.slug, '/content/plan'), { week: monday }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['content', info.slug] }),
  })
  const v = q.data
  const selected = v?.posts.find(p => p.id === open)
  const go = (days: number) => { if (v) { setWeek(addDays(v.week, days)); setOpen(null); plan.reset() } }
  const error = plan.error as ApiError | null
  const writing = v?.posts.filter(p => p.status === 'Waiting').length ?? 0
  const over = v ? addDays(v.week, 6) < v.today : false
  return (
    <>
      {q.isLoading && <SkeletonRows rows={5} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {v && (
        <>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <Button variant="quiet" aria-label="The week before" onClick={() => go(-7)}>←</Button>
            <h2 className="min-w-44 text-center font-semibold" aria-live="polite">{dayLabel(v.week)} to {dayLabel(addDays(v.week, 6))}</h2>
            <Button variant="quiet" aria-label="The week after" onClick={() => go(7)}>→</Button>
            {writing > 0 && <span role="status" className="text-muted">{writing} being written…</span>}
            {info.canManage && !over && <Button className="ml-auto" disabled={plan.isPending} onClick={() => plan.mutate(v.week)}>{plan.isPending ? 'Planning…' : 'Plan this week'}</Button>}
          </div>
          {!v.aiOn && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">AI is off. A week can still be planned, but the drafts stay empty until someone writes them.</p>}
          {error && <ErrorNote message={error.message} details={error.details} />}
          {plan.data?.added === 0 && <p role="status" className="text-sm text-muted">Every slot of this week is planned already.</p>}
          {v.posts.length === 0
            ? <EmptyState title="Nothing planned for this week" hint={info.canManage && !over ? '“Plan this week” makes one draft for every slot that is still to come.' : 'A manager plans the weeks.'} />
            : <Week v={v} open={open} onOpen={id => setOpen(o => o === id ? null : id)} />}
          {selected && <ContentPostPanel key={selected.id} p={selected} info={info} aiOn={v.aiOn} onClose={() => setOpen(null)} />}
          <ContentSetup v={v} info={info} />
        </>
      )}
    </>
  )
}

/** Seven columns on a wide screen; on a small one the days with posts, one below the other. */
function Week({ v, open, onOpen }: { v: ContentView; open: string | null; onOpen: (id: string) => void }) {
  return (
    <ol aria-label="The week" className="grid gap-3 lg:grid-cols-7 lg:gap-2">
      {Array.from({ length: 7 }, (_, i) => addDays(v.week, i)).map(day => {
        const posts = v.posts.filter(p => p.day === day)
        return (
          <li key={day} className={`min-w-0 rounded-card border p-2 ${day === v.today ? 'border-brand' : 'border-line'} ${posts.length === 0 ? 'hidden lg:block' : ''}`}>
            <p className={`mb-2 px-1 text-label font-medium ${day === v.today ? 'text-brand' : 'text-muted'}`}>{dayLabel(day)}{day === v.today && ' · today'}</p>
            <ul className="space-y-2">{posts.map(p => <li key={p.id}><PostButton p={p} active={p.id === open} onClick={() => onOpen(p.id)} /></li>)}</ul>
          </li>
        )
      })}
    </ol>
  )
}

function PostButton({ p, active, onClick }: { p: ContentPost; active: boolean; onClick: () => void }) {
  const chip = contentChip(p)
  return (
    <button onClick={onClick} aria-expanded={active}
      className={`w-full space-y-1.5 rounded-lg border bg-surface p-2.5 text-left text-sm shadow-sm hover:bg-sunken ${active ? 'border-brand' : 'border-line'} ${p.status === 'Skipped' ? 'opacity-60' : ''}`}>
      <span className="block text-label text-muted">{hourLabel(p.hour)} · {p.channel} {p.format.toLowerCase()}</span>
      <span className={`block font-medium break-words ${p.status === 'Skipped' ? 'line-through' : ''}`}>{p.topic || p.theme}</span>
      <Chip tone={chip.tone}>{chip.label}</Chip>
    </button>
  )
}
