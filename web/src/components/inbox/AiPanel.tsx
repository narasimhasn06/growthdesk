import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPost, type ApiError } from '../../lib/api'
import { categoryLabel, moodTone, type DraftDecision } from '../../lib/ai'
import { verdictTone, ws } from '../../lib/crm'
import { maxBody, messageChannelLabel, timeAgo, urgencyTone, type ConversationView } from '../../lib/inbox'
import { DraftCheck } from '../DraftCheck'
import { Button, Chip, ErrorNote, fieldClass } from '../ui'

/** Day 8: what the AI made of the thread: a "needs a person" banner, the summary, the latest message's labels, and "Ask AI again". */
export function AiSummary({ slug, view, canEdit }: { slug: string; view: ConversationView; canEdit: boolean }) {
  const qc = useQueryClient()
  const c = view.conversation
  const ai = view.ai
  const id = c.id
  const ask = useMutation({
    mutationFn: () => apiPost<{ queued: number }>(ws(slug, `/inbox/conversations/${id}/analyze`)),
    onSuccess: () => {
      // The worker answers within seconds; the thread refreshes every 5 seconds anyway, this makes it sooner.
      window.setTimeout(() => {
        qc.invalidateQueries({ queryKey: ['conversation', slug, id] })
        qc.invalidateQueries({ queryKey: ['inbox'] })
      }, 2500)
    },
  })
  const hasCustomer = view.messages.some(m => m.direction === 'In')
  if (!hasCustomer) return null
  const error = ask.error as ApiError | null

  return (
    <div className="space-y-2 border-b border-line bg-sunken/40 px-3 py-2 sm:px-4">
      {c.needsHuman && (
        <p role="note" className="rounded-lg border border-bad/30 bg-bad-soft px-3 py-2 text-sm text-bad">
          <span className="font-semibold">Needs a person.</span> {c.humanReason ?? 'The AI will not suggest a reply here.'}
        </p>
      )}
      <div className="flex flex-wrap items-start gap-x-3 gap-y-1">
        <div className="min-w-0 flex-1">
          <p className="text-label font-semibold uppercase tracking-wide text-muted">
            {ai.by === 'ai' ? `AI summary · ${ai.provider}` : ai.by === 'rules' ? 'Labels by keyword rules' : 'AI'}
            {ai.at && <span className="font-normal normal-case tracking-normal"> · {timeAgo(ai.at)}</span>}
          </p>
          <p className="text-sm">
            {ai.summary
              ?? (ai.by === null ? 'Not looked at yet.'
                : ai.by === 'ai' ? "No summary: the checker found that the AI's version didn't match the conversation."
                : ai.enabled ? 'No summary: the AI was busy or unreachable, so keyword rules labelled this one.'
                  : 'AI is off, so there is no summary or suggested reply. Add AI_PROVIDER and its key in .env to switch it on.')}
          </p>
          {c.aiCategory && (
            <p className="mt-1 flex flex-wrap items-center gap-1">
              <Chip>{categoryLabel[c.aiCategory]}</Chip>
              {c.aiUrgency && <Chip tone={urgencyTone[c.aiUrgency]}>AI: {c.aiUrgency}</Chip>}
              {c.aiMood && <Chip tone={moodTone[c.aiMood]}>{c.aiMood}</Chip>}
            </p>
          )}
        </div>
        {canEdit && (
          <Button variant="quiet" className="!min-h-8 px-3 text-xs" disabled={ask.isPending || ask.isSuccess} onClick={() => ask.mutate()}>
            {ask.isPending ? 'Asking…' : ask.isSuccess ? 'Asked' : 'Ask AI again'}
          </Button>
        )}
      </div>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </div>
  )
}

/** Day 8: the suggested reply, shown as a pending bubble. Nothing is sent until a person approves it (ADR 0001, decision 7). */
export function DraftCard({ slug, view, canEdit }: { slug: string; view: ConversationView; canEdit: boolean }) {
  const draft = view.ai.draft
  if (!draft) return null
  return <DraftEditor key={draft.id} slug={slug} view={view} canEdit={canEdit} />
}

function DraftEditor({ slug, view, canEdit }: { slug: string; view: ConversationView; canEdit: boolean }) {
  const qc = useQueryClient()
  const draft = view.ai.draft!
  const [body, setBody] = useState(draft.body)
  const [done, setDone] = useState<string | null>(null)
  const option = view.replyOptions.find(o => o.channel === draft.channel)
  const blocked = option?.verdict === 'Blocked'
  const edited = body.trim() !== draft.body
  const max = maxBody(draft.channel)
  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['conversation', slug, view.conversation.id] })
    qc.invalidateQueries({ queryKey: ['inbox'] })
    qc.invalidateQueries({ queryKey: ['ai', slug] })
  }
  const approve = useMutation({
    mutationFn: () => apiPost<DraftDecision>(ws(slug, `/ai/drafts/${draft.id}/approve`), { body: edited ? body.trim() : undefined }),
    onSuccess: r => {
      setDone(r.reply?.verdict === 'Deferred' ? `Approved. Held until texting hours: ${r.reply.reason}` : 'Approved and sent.')
      refresh()
    },
  })
  const reject = useMutation({
    mutationFn: () => apiPost<DraftDecision>(ws(slug, `/ai/drafts/${draft.id}/reject`), {}),
    onSuccess: () => { setDone('Rejected.'); refresh() },
  })
  const error = (approve.error ?? reject.error) as ApiError | null
  const busy = approve.isPending || reject.isPending

  return (
    <div className="flex flex-row-reverse">
      <section aria-label="Suggested reply" className="w-full max-w-[85%] space-y-2 rounded-2xl rounded-br-sm border border-dashed border-info/50 bg-info-soft/40 px-3 py-2 sm:max-w-[75%]">
        <p className="flex flex-wrap items-center gap-1.5 text-[11px] text-muted">
          <Chip tone="info">Suggested reply</Chip>
          <span>{messageChannelLabel[draft.channel]} · {draft.model} · {timeAgo(draft.createdAt)}</span>
          {option && <Chip tone={verdictTone[option.verdict]}>{option.verdict}</Chip>}
        </p>
        {canEdit ? (
          <textarea className={`${fieldClass} min-h-20 resize-y`} rows={3} value={body} aria-label="Suggested reply text"
            onChange={e => { setBody(e.target.value); setDone(null) }} />
        ) : <p className="whitespace-pre-wrap break-words text-sm">{draft.body}</p>}
        <DraftCheck draft={draft} />
        {blocked && <p className="text-label text-bad">{option?.reason} Reject it, or answer on another channel below.</p>}
        {canEdit && (
          <div className="flex flex-wrap items-center gap-2">
            <Button className="!min-h-9 px-3" disabled={busy || blocked || body.trim().length === 0 || body.length > max}
              onClick={() => approve.mutate()}>
              {approve.isPending ? 'Sending…' : edited ? 'Send edited reply' : 'Approve and send'}
            </Button>
            <Button variant="quiet" className="!min-h-9 px-3" disabled={busy} onClick={() => reject.mutate()}>Reject</Button>
            {edited && <button type="button" className="text-label text-brand hover:underline" onClick={() => setBody(draft.body)}>Undo edits</button>}
            <span className={`ml-auto text-label ${body.length > max ? 'text-bad' : 'text-muted'}`}>{body.length.toLocaleString()} / {max.toLocaleString()}</span>
          </div>
        )}
        {!canEdit && <p className="text-label text-muted">Your role is read-only, so you can't approve it.</p>}
        {done && <p role="status" className="text-sm text-ok">{done}</p>}
        {error && <ErrorNote message={error.message} details={error.details} />}
      </section>
    </div>
  )
}
