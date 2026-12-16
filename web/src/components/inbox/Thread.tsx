import { useEffect, useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiAction, apiPutAction, type ApiError } from '../../lib/api'
import { categoryLabel, moodTone } from '../../lib/ai'
import { ws, type Member, type WorkspaceInfo } from '../../lib/crm'
import {
  initials, messageChannelLabel, messageStatusTone, shortTime, urgencyTone,
  type ConversationView, type InboxMessage,
} from '../../lib/inbox'
import { TemperatureChip } from '../Score'
import { Button, Chip, EmptyState, ErrorNote, SkeletonRows } from '../ui'
import { AiSummary, DraftCard } from './AiPanel'
import { ContactPanel } from './ContactPanel'
import { ReplyBox } from './ReplyBox'

/** Day 7: one conversation: header with actions, the messages, the reply box, and the contact panel beside it.
 *  Day 8: the AI summary and labels under the header, and the AI's suggested reply after the last message. */
export function Thread({ slug, id, workspace, onBack, onOpen }: {
  slug: string; id: string; workspace: string | null; onBack: () => void; onOpen: (slug: string, path: string) => void
}) {
  const qc = useQueryClient()
  const [details, setDetails] = useState(false)
  const info = useQuery({ queryKey: ['ws', slug], queryFn: () => api<WorkspaceInfo>(ws(slug)) })
  const key = ['conversation', slug, id]
  const view = useQuery({
    queryKey: key, queryFn: () => api<ConversationView>(ws(slug, `/inbox/conversations/${id}`)),
    refetchInterval: 5_000, staleTime: 0,
  })
  const canEdit = info.data?.canEdit ?? false
  const canManage = info.data?.canManage ?? false
  const members = useQuery({
    queryKey: ['members', slug], queryFn: () => api<Member[]>(ws(slug, '/members')), enabled: canManage,
  })
  const refresh = () => { qc.invalidateQueries({ queryKey: key }); qc.invalidateQueries({ queryKey: ['inbox'] }) }
  const setStatus = useMutation({
    mutationFn: (status: 'Open' | 'Closed') => apiPutAction(ws(slug, `/inbox/conversations/${id}/status`), { status }),
    onSuccess: refresh,
  })
  // Day 10: a person had the thread; the menu bot answers again from the customer's next message
  const resumeBot = useMutation({
    mutationFn: () => apiAction(ws(slug, `/inbox/conversations/${id}/bot`)),
    onSuccess: refresh,
  })
  const assign = useMutation({
    mutationFn: (memberId: string | null) => apiPutAction(ws(slug, `/inbox/conversations/${id}/assignee`), { memberId }),
    onSuccess: refresh,
  })

  // Opening a thread marks it read, once per new inbound message.
  const unread = view.data?.conversation.unread ?? 0
  const lastAt = view.data?.conversation.lastMessageAt
  const marked = useRef('')
  useEffect(() => {
    if (!canEdit || unread === 0 || !lastAt) return
    const mark = `${id}:${lastAt}`
    if (marked.current === mark) return
    marked.current = mark
    apiAction(ws(slug, `/inbox/conversations/${id}/read`))
      .then(() => {
        qc.invalidateQueries({ queryKey: ['conversation', slug, id] })
        qc.invalidateQueries({ queryKey: ['inbox'] })
      })
      .catch(() => { marked.current = '' })
  }, [canEdit, unread, lastAt, id, slug, qc])

  // Keep the newest message in view.
  const end = useRef<HTMLDivElement>(null)
  const count = view.data?.messages.length ?? 0
  useEffect(() => { end.current?.scrollIntoView({ block: 'end' }) }, [count, id])

  if (view.isLoading || info.isLoading) return <div className="p-4"><SkeletonRows rows={6} /></div>
  const error = (view.error ?? info.error) as ApiError | null
  if (error) {
    return (
      <div className="space-y-3 p-4">
        <BackButton onBack={onBack} />
        {error.status === 404
          ? <EmptyState title="Conversation not found" hint="It may belong to another workspace, or not be assigned to you." />
          : <ErrorNote message={error.message} />}
      </div>
    )
  }
  const v = view.data!
  const c = v.conversation
  const actionError = (setStatus.error ?? assign.error ?? resumeBot.error) as ApiError | null

  return (
    <div className="flex md:h-full md:min-h-0">
      <div className="flex min-w-0 flex-1 flex-col">
        <header className="flex flex-wrap items-center gap-2 border-b border-line px-3 py-2 sm:px-4">
          <BackButton onBack={onBack} />
          <div className="mr-auto min-w-0">
            <h2 className="truncate font-semibold">{v.contact.name}</h2>
            <p className="flex flex-wrap items-center gap-1.5 text-label text-muted">
              {workspace && <span>{workspace} ·</span>}
              {c.stageName && <span>{c.stageName}</span>}
              <TemperatureChip temperature={c.temperature} score={c.score ?? undefined} />
              <Chip tone={urgencyTone[c.urgency]}>{c.urgency}</Chip>
              {c.optedOut && <Chip tone="bad">Opted out</Chip>}
              {c.needsHuman && <Chip tone="bad">Needs a person</Chip>}
              {c.botStage === 'Menu' && <Chip tone="info">Bot: menu{c.botLanguage === 'ar' ? ' (Arabic)' : ''}</Chip>}
              {c.botStage === 'Staff' && <Chip>Bot paused</Chip>}
            </p>
          </div>
          {canManage && members.data && (
            <select aria-label="Assign conversation" value={c.assignedMemberId ?? ''} disabled={assign.isPending}
              onChange={e => assign.mutate(e.target.value || null)}
              className="max-w-40 rounded-lg border border-line bg-surface px-2 py-1.5 text-sm">
              <option value="">Unassigned</option>
              {members.data.filter(m => m.active && m.role !== 'Viewer').map(m => <option key={m.id} value={m.id}>{m.displayName}</option>)}
            </select>
          )}
          {!canManage && c.assignedTo && <span className="text-label text-muted">Assigned to {c.assignedTo}</span>}
          {canEdit && c.botStage === 'Staff' && (
            <Button variant="quiet" disabled={resumeBot.isPending} className="min-h-9 px-3" title="The menu bot answers again from their next message"
              onClick={() => resumeBot.mutate()}>
              Hand back to bot
            </Button>
          )}
          {canEdit && (
            <Button variant="quiet" disabled={setStatus.isPending} className="min-h-9 px-3"
              onClick={() => setStatus.mutate(c.status === 'Open' ? 'Closed' : 'Open')}>
              {c.status === 'Open' ? 'Close' : 'Reopen'}
            </Button>
          )}
          <Button variant="quiet" className="min-h-9 px-3 xl:hidden" aria-expanded={details} onClick={() => setDetails(d => !d)}>
            {details ? 'Hide details' : 'Details'}
          </Button>
        </header>
        {actionError && <div className="px-4 pt-2"><ErrorNote message={actionError.message} details={actionError.details} /></div>}
        {details && info.data && (
          <div className="max-h-[60dvh] overflow-y-auto border-b border-line bg-surface xl:hidden">
            <ContactPanel info={info.data} view={v} onOpen={p => onOpen(slug, p)} />
          </div>
        )}
        <AiSummary slug={slug} view={v} canEdit={canEdit} />
        <div className="flex-1 space-y-3 px-3 py-4 sm:px-4 md:min-h-0 md:overflow-y-auto" aria-live="polite">
          {v.messages.length === 0
            ? <p className="py-8 text-center text-sm text-muted">No messages yet. Write first below.</p>
            : v.messages.map(m => <Bubble key={m.id} m={m} name={v.contact.name} />)}
          {c.status === 'Open' && <DraftCard slug={slug} view={v} canEdit={canEdit} />}
          {c.status === 'Closed' && <p className="text-center text-label text-muted">Closed. A new message from them opens it again.</p>}
          <div ref={end} />
        </div>
        <div className="sticky bottom-14 z-10 md:static">
          <ReplyBox key={id} slug={slug} view={v} canEdit={canEdit} />
        </div>
      </div>
      {info.data && (
        <aside className="hidden w-72 shrink-0 overflow-y-auto border-l border-line bg-surface xl:block" aria-label="Contact details">
          <ContactPanel info={info.data} view={v} onOpen={p => onOpen(slug, p)} />
        </aside>
      )}
    </div>
  )
}

function BackButton({ onBack }: { onBack: () => void }) {
  return (
    <button type="button" onClick={onBack} aria-label="Back to conversations"
      className="rounded-lg px-2 py-1 text-sm text-muted hover:bg-sunken md:hidden">← Back</button>
  )
}

function Bubble({ m, name }: { m: InboxMessage; name: string }) {
  const out = m.direction === 'Out'
  return (
    <div className={`flex gap-2 ${out ? 'flex-row-reverse' : ''}`}>
      {!out && <span aria-hidden className="mt-1 grid size-7 shrink-0 place-items-center rounded-full bg-sunken text-[11px] font-semibold text-muted">{initials(name)}</span>}
      <div className={`max-w-[85%] rounded-2xl px-3 py-2 text-sm sm:max-w-[75%] ${out ? 'rounded-br-sm bg-brand-soft' : 'rounded-bl-sm border border-line bg-surface'}`}>
        {m.subject && <p className="mb-1 font-semibold">{m.subject}</p>}
        <p className="whitespace-pre-wrap break-words">{m.body}</p>
        <p className="mt-1 flex flex-wrap items-center gap-1.5 text-[11px] text-muted">
          <span>{messageChannelLabel[m.channel]}</span>
          <span>·</span>
          <time dateTime={m.at}>{shortTime(m.at)}</time>
          {out && <><span>· {m.by}</span><Chip tone={messageStatusTone[m.status]}>{m.status}</Chip></>}
        </p>
        {m.detail && (out || m.status !== 'Received') && <p className="mt-1 text-[11px] text-muted">{m.detail}</p>}
        {!out && m.aiCategory && (
          <p className="mt-1 flex flex-wrap items-center gap-1 text-[11px] text-muted"
            title={m.aiBy === 'ai' ? 'Labelled by the AI' : 'Labelled by keyword rules'}>
            <span>{m.aiBy === 'ai' ? 'AI:' : 'Rules:'}</span>
            <Chip>{categoryLabel[m.aiCategory]}</Chip>
            {m.aiUrgency && m.aiUrgency !== 'Normal' && <Chip tone={urgencyTone[m.aiUrgency]}>{m.aiUrgency}</Chip>}
            {m.aiMood && m.aiMood !== 'Neutral' && <Chip tone={moodTone[m.aiMood]}>{m.aiMood}</Chip>}
          </p>
        )}
      </div>
    </div>
  )
}
