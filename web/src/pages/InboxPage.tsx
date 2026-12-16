import { useEffect, useRef, useState } from 'react'
import { useNavigate, useParams, useSearchParams } from 'react-router'
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type Pipeline, type WorkspaceInfo } from '../lib/crm'
import {
  channelShort, initials, listQuery, messageChannelLabel, messageChannels, timeAgo, toDate, urgencies, urgencyTone,
  type ConversationList, type InboxFilters, type InboxReview, type InboxRow, type InboxStatus, type MessageChannel, type Urgency,
} from '../lib/inbox'
import { categoryLabel } from '../lib/ai'
import type { CallResult } from '../lib/calls'
import { useWorkspace } from '../lib/workspaceContext'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { TemperatureChip } from '../components/Score'
import { Button, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from '../components/ui'
import { Thread } from '../components/inbox/Thread'

export default function InboxPage() {
  return <WorkspaceGate>{info => <Inbox info={info} />}</WorkspaceGate>
}

type Sort = 'newest' | 'urgent'
const statuses: { value: InboxStatus; label: string }[] = [
  { value: 'open', label: 'Open' }, { value: 'closed', label: 'Closed' }, { value: 'all', label: 'All' },
]
const urgencyRank: Record<Urgency, number> = { High: 0, Normal: 1, Low: 2 }

function readFilters(sp: URLSearchParams): InboxFilters {
  const status = sp.get('status')
  const channel = sp.get('channel')
  const urgency = sp.get('urgency')
  const review = sp.get('review')
  return {
    status: status === 'closed' || status === 'all' ? status : 'open',
    channel: messageChannels.includes(channel as MessageChannel) ? channel as MessageChannel : '',
    stageId: sp.get('stage') ?? '',
    urgency: urgencies.includes(urgency as Urgency) ? urgency as Urgency : '',
    unread: sp.get('unread') === '1',
    search: sp.get('q') ?? '',
    review: review === 'draft' || review === 'human' ? review as InboxReview : '',
  }
}

/** Most urgent first; inside a level, whoever has waited longest first. Otherwise newest first. */
function sortRows(rows: InboxRow[], sort: Sort) {
  const t = (r: InboxRow) => toDate(r.lastMessageAt).getTime()
  return [...rows].sort((a, b) => sort === 'urgent'
    ? urgencyRank[a.urgency] - urgencyRank[b.urgency] || (a.urgency === 'Low' ? t(b) - t(a) : t(a) - t(b))
    : t(b) - t(a))
}

/** Day 7: the unified inbox. Thread list with filters on the left, the open conversation and its contact on the right. */
function Inbox({ info }: { info: WorkspaceInfo }) {
  const { slug: openSlug, id } = useParams()
  const [sp, setSp] = useSearchParams()
  const navigate = useNavigate()
  const { workspaces, select } = useWorkspace()
  const all = sp.get('ws') === 'all' && (workspaces?.length ?? 0) > 1
  const sort: Sort = sp.get('sort') === 'urgent' ? 'urgent' : 'newest'
  const f = readFilters(sp)
  const search = sp.toString()
  const keep = search ? `?${search}` : ''

  // Builds on the latest address, not this render's, so two quick changes in a row don't undo each other.
  const latest = useRef(sp)
  useEffect(() => { latest.current = sp }, [sp])
  const set = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(latest.current)
    for (const [k, v] of Object.entries(changes)) { if (v) next.set(k, v); else next.delete(k) }
    latest.current = next
    setSp(next, { replace: true })
  }

  const pipelines = useQuery({
    queryKey: ['pipelines', info.slug], queryFn: () => api<Pipeline[]>(ws(info.slug, '/pipelines')), enabled: !all,
  })
  const stageKnown = !f.stageId || !pipelines.data || pipelines.data.some(p => p.stages.some(s => s.id === f.stageId))
  const qs = listQuery({ ...f, stageId: stageKnown ? f.stageId : '' }, !all)

  const targets = all ? (workspaces ?? []).map(w => ({ slug: w.slug, name: w.name })) : [{ slug: info.slug, name: info.name }]
  const results = useQueries({
    queries: targets.map(t => ({
      queryKey: ['inbox', t.slug, qs],
      queryFn: () => api<ConversationList>(ws(t.slug, `/inbox/conversations${qs}`)),
      refetchInterval: 10_000,
    })),
  })
  const loading = results.some(r => r.isLoading)
  const error = results.find(r => r.error)?.error as Error | undefined
  const rows = sortRows(results.flatMap((r, i) =>
    (r.data?.items ?? []).map(c => ({ ...c, slug: targets[i]!.slug, workspace: targets[i]!.name }))), sort)
  const total = results.reduce((n, r) => n + (r.data?.total ?? 0), 0)
  const unread = results.reduce((n, r) => n + (r.data?.unread ?? 0), 0)

  // Switching workspace (header switcher) closes a thread that belongs to another one, unless all are shown.
  useEffect(() => {
    if (!all && openSlug && openSlug !== info.slug) navigate(`/inbox${keep}`, { replace: true })
  }, [all, openSlug, info.slug, keep, navigate])

  const open = (r: InboxRow) => navigate(`/inbox/${r.slug}/${r.id}${keep}`)
  const back = () => navigate(`/inbox${keep}`)
  const openElsewhere = (slug: string, path: string) => { if (slug !== info.slug) select(slug); navigate(path) }
  const filtered = !!(f.channel || f.stageId || f.urgency || f.unread || f.search || f.review || f.status !== 'open')
  const threadOpen = !!(openSlug && id)

  return (
    <div className="-m-4 md:-m-6 md:grid md:h-[calc(100dvh-3.6rem)] md:grid-cols-[19rem_minmax(0,1fr)] lg:grid-cols-[23rem_minmax(0,1fr)]">
      <section aria-label="Conversations"
        className={`${threadOpen ? 'hidden md:flex' : 'flex'} min-w-0 flex-col border-line bg-surface md:min-h-0 md:border-r`}>
        <div className="space-y-2 border-b border-line p-3">
          <div className="flex items-baseline justify-between gap-2">
            <h1 className="text-lg font-semibold tracking-tight">Inbox</h1>
            <p className="text-label text-muted" aria-live="polite">
              {loading ? 'Loading…' : `${total} ${f.status === 'all' ? '' : f.status} · ${unread} unread`}
            </p>
          </div>
          <SearchBox value={f.search} onChange={q => set({ q: q || null })} />
          <div className="grid grid-cols-2 gap-2">
            {(workspaces?.length ?? 0) > 1 && (
              <select aria-label="Workspace" className={fieldClass} value={all ? 'all' : info.slug}
                onChange={e => {
                  if (e.target.value === 'all') set({ ws: 'all', stage: null })
                  else { select(e.target.value); set({ ws: null, stage: null }) }
                }}>
                <option value="all">All my workspaces</option>
                {workspaces!.map(w => <option key={w.slug} value={w.slug}>{w.name}</option>)}
              </select>
            )}
            <select aria-label="Channel" className={fieldClass} value={f.channel} onChange={e => set({ channel: e.target.value || null })}>
              <option value="">All channels</option>
              {messageChannels.map(c => <option key={c} value={c}>{messageChannelLabel[c]}</option>)}
            </select>
            <select aria-label="Stage" className={fieldClass} value={stageKnown ? f.stageId : ''} disabled={all}
              title={all ? 'Stages belong to one workspace: choose a workspace first' : undefined}
              onChange={e => set({ stage: e.target.value || null })}>
              <option value="">{all ? 'Stage (one workspace)' : 'All stages'}</option>
              {!all && pipelines.data?.map(p => (
                <optgroup key={p.id} label={p.name}>
                  {[...p.stages].sort((a, b) => a.position - b.position).map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
                </optgroup>
              ))}
            </select>
            <select aria-label="Urgency" className={fieldClass} value={f.urgency} onChange={e => set({ urgency: e.target.value || null })}>
              <option value="">Any urgency</option>
              {urgencies.map(u => <option key={u} value={u}>{u} urgency</option>)}
            </select>
            <select aria-label="AI review" className={fieldClass} value={f.review} onChange={e => set({ review: e.target.value || null })}>
              <option value="">Any AI state</option>
              <option value="draft">AI draft waiting</option>
              <option value="human">Needs a person</option>
            </select>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <div role="group" aria-label="Status" className="inline-flex overflow-hidden rounded-lg border border-line">
              {statuses.map(s => (
                <button key={s.value} type="button" aria-pressed={f.status === s.value}
                  onClick={() => set({ status: s.value === 'open' ? null : s.value })}
                  className={`px-2.5 py-1 text-sm ${f.status === s.value ? 'bg-brand text-on-brand' : 'hover:bg-sunken'}`}>{s.label}</button>
              ))}
            </div>
            <label className="inline-flex items-center gap-1.5 text-sm">
              <input type="checkbox" checked={f.unread} onChange={e => set({ unread: e.target.checked ? '1' : null })} /> Unread
            </label>
            <select aria-label="Sort" className="ml-auto rounded-lg border border-line bg-surface px-2 py-1 text-sm" value={sort}
              onChange={e => set({ sort: e.target.value === 'urgent' ? 'urgent' : null })}>
              <option value="newest">Newest</option>
              <option value="urgent">Most urgent</option>
            </select>
          </div>
          {filtered && (
            <button type="button" className="text-label font-medium text-brand hover:underline"
              onClick={() => set({ channel: null, stage: null, urgency: null, unread: null, q: null, status: null, review: null })}>Clear filters</button>
          )}
          {!all && info.canManage && <Simulate slug={info.slug} onFiled={cid => navigate(`/inbox/${info.slug}/${cid}${keep}`)} />}
        </div>
        <div className="flex-1 md:min-h-0 md:overflow-y-auto">
          {error && <div className="p-3"><ErrorNote message={error.message} /></div>}
          {loading ? <div className="p-3"><SkeletonRows rows={6} /></div>
            : rows.length === 0 ? (
              <div className="p-3">
                <EmptyState title={filtered ? 'No conversations match' : 'No conversations yet'}
                  hint={filtered ? 'Try fewer filters.' : 'Messages from email, SMS, WhatsApp, Telegram and the website chat land here.'} />
              </div>
            ) : (
              <ul>
                {rows.map(r => <RowItem key={`${r.slug}:${r.id}`} r={r} showWorkspace={all}
                  active={r.slug === openSlug && r.id === id} onOpen={() => open(r)} />)}
              </ul>
            )}
        </div>
      </section>
      <section aria-label="Conversation" className={`${threadOpen ? 'block' : 'hidden md:block'} min-w-0 md:min-h-0`}>
        {threadOpen
          ? <Thread key={`${openSlug}:${id}`} slug={openSlug!} id={id!}
              workspace={all ? (workspaces?.find(w => w.slug === openSlug)?.name ?? null) : null}
              onBack={back} onOpen={openElsewhere} />
          : <div className="grid h-full place-items-center p-6">
              <EmptyState title="Choose a conversation" hint="Its messages, the reply box and the contact's stage, score and consent open here." />
            </div>}
      </section>
    </div>
  )
}

function RowItem({ r, active, showWorkspace, onOpen }: { r: InboxRow; active: boolean; showWorkspace: boolean; onOpen: () => void }) {
  return (
    <li className="border-b border-line">
      <button type="button" onClick={onOpen} aria-current={active ? 'true' : undefined}
        className={`flex w-full gap-3 px-3 py-3 text-left ${active ? 'bg-brand-soft' : 'hover:bg-sunken'}`}>
        <span aria-hidden className="relative mt-0.5 grid size-9 shrink-0 place-items-center rounded-full bg-sunken text-xs font-semibold text-muted">
          {initials(r.contactName)}
          {(r.urgency === 'High' || (r.needsHuman && r.status === 'Open')) && <span className="absolute -right-0.5 -top-0.5 size-2.5 rounded-full border-2 border-surface bg-bad" />}
        </span>
        <span className="min-w-0 flex-1">
          <span className="flex items-baseline justify-between gap-2">
            <span className={`truncate ${r.unread > 0 ? 'font-semibold' : 'font-medium'}`}>{r.contactName}</span>
            <time className="shrink-0 text-label text-muted" dateTime={r.lastMessageAt}>{timeAgo(r.lastMessageAt)}</time>
          </span>
          <span className={`block truncate text-sm ${r.unread > 0 ? 'text-ink' : 'text-muted'}`}>
            {r.lastDirection === 'Out' && <span className="text-muted">You: </span>}{r.lastPreview}
          </span>
          <span className="mt-1.5 flex flex-wrap items-center gap-1">
            {r.unread > 0 && <span className="rounded-full bg-brand px-1.5 text-[11px] font-semibold text-on-brand" aria-label={`${r.unread} unread`}>{r.unread}</span>}
            {r.urgency !== 'Low' && <span title={r.urgencyReason}><Chip tone={urgencyTone[r.urgency]}>{r.urgency}</Chip></span>}
            {r.aiUrgency === 'High' && r.urgency !== 'High' && r.lastDirection === 'In' && <span title="The AI rates the latest message as urgent"><Chip tone="bad">AI: High</Chip></span>}
            {r.needsHuman && r.status === 'Open' && <span title={r.humanReason ?? undefined}><Chip tone="bad">Needs a person</Chip></span>}
            {r.hasDraft && <Chip tone="info">AI draft</Chip>}
            {r.aiCategory && r.aiCategory !== 'Other' && <span className="rounded border border-line px-1 text-[10px] text-muted">{categoryLabel[r.aiCategory]}</span>}
            {r.stageName && <Chip>{r.stageName}</Chip>}
            <TemperatureChip temperature={r.temperature} score={r.score ?? undefined} />
            {r.channels.map(c => <span key={c} className="rounded border border-line px-1 text-[10px] text-muted">{channelShort[c]}</span>)}
            {r.optedOut && <Chip tone="bad">Opted out</Chip>}
            {showWorkspace && <span className="text-[11px] text-muted">· {r.workspace}</span>}
          </span>
        </span>
      </button>
    </li>
  )
}

/** Waits for a pause in typing before it searches, so each key press doesn't fetch. */
function SearchBox({ value, onChange }: { value: string; onChange: (q: string) => void }) {
  const [text, setText] = useState(value)
  const [seen, setSeen] = useState(value)
  if (value !== seen) { setSeen(value); setText(value) }   // "Clear filters" empties it from outside
  useEffect(() => {
    if (text === value) return
    const t = window.setTimeout(() => onChange(text), 300)
    return () => window.clearTimeout(t)
  }, [text, value, onChange])
  return (
    <input type="search" className={fieldClass} placeholder="Search name, email, phone or message" aria-label="Search conversations"
      value={text} onChange={e => setText(e.target.value)} />
  )
}

type SimulateResult = { outcome: string; reason: string; conversationId: string | null }

/** Day 11: a manager can file a made-up customer message, as if it came in by SMS, WhatsApp, Telegram or email, to try
 *  the menu bot and the AI texter without a live number. Nothing goes out: replies to made-up numbers are dry runs. */
function Simulate({ slug, onFiled }: { slug: string; onFiled: (conversationId: string) => void }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ channel: 'Sms', from: '', name: '', text: '' })
  const call = form.channel === 'Call'
  const send = useMutation({
    mutationFn: async (): Promise<SimulateResult> => {
      if (!call) return apiPost<SimulateResult>(ws(slug, '/inbox/simulate'), { ...form, name: form.name || null })
      // Day 12: a missed call, as if Twilio had reported it; then open the caller's thread (the text-back is in it)
      const r = await apiPost<CallResult>(ws(slug, '/calls/simulate'), { from: form.from, name: form.name || null })
      const thread = r.contactId ? await apiPost<{ conversationId: string }>(ws(slug, `/contacts/${r.contactId}/conversation`)) : null
      return { outcome: r.outcome, reason: r.textBack ?? r.reason, conversationId: thread?.conversationId ?? null }
    },
    onSuccess: r => {
      qc.invalidateQueries({ queryKey: ['inbox'] })
      setForm(f => ({ ...f, text: '' }))
      if (r.conversationId) onFiled(r.conversationId)
    },
  })
  const error = send.error as ApiError | null
  const fromHint = call ? 'the caller\'s phone, e.g. 07700 900123' : form.channel === 'Email' ? 'their email' : form.channel === 'Telegram' ? 'a chat id, e.g. 1234567' : 'their phone, e.g. 07700 900123'
  return (
    <details className="rounded-lg border border-line p-2 text-sm">
      <summary className="cursor-pointer font-medium">Simulate a customer message</summary>
      <form className="mt-2 grid gap-2" onSubmit={e => { e.preventDefault(); send.mutate() }}>
        <p className="text-label text-muted">Files a made-up message or missed call as if it had just arrived. Use a lead's phone to reply as them. Replies to made-up numbers are dry runs.</p>
        <div className="grid grid-cols-2 gap-2">
          <select aria-label="Channel" className={fieldClass} value={form.channel} onChange={e => setForm(f => ({ ...f, channel: e.target.value }))}>
            {['Sms', 'WhatsApp', 'Telegram', 'Email'].map(c => <option key={c} value={c}>{messageChannelLabel[c as MessageChannel] ?? c}</option>)}
            <option value="Call">Missed call</option>
          </select>
          <input aria-label="Name (optional)" placeholder="Name (optional)" className={fieldClass} maxLength={120} value={form.name}
            onChange={e => setForm(f => ({ ...f, name: e.target.value }))} />
        </div>
        <input aria-label="From" placeholder={fromHint} className={fieldClass} maxLength={254} required value={form.from}
          onChange={e => setForm(f => ({ ...f, from: e.target.value }))} />
        {!call && <textarea aria-label="Message" placeholder="What they write" className={`${fieldClass} min-h-16`} maxLength={4000} required value={form.text}
          onChange={e => setForm(f => ({ ...f, text: e.target.value }))} />}
        {error && <ErrorNote message={error.message} details={error.details} />}
        {send.data && !send.data.conversationId && <p className="text-label text-warn">{send.data.reason}</p>}
        <Button type="submit" disabled={send.isPending || !form.from.trim() || (!call && !form.text.trim())}>{send.isPending ? 'Filing…' : call ? 'Ring and miss the call' : 'File the message'}</Button>
      </form>
    </details>
  )
}
