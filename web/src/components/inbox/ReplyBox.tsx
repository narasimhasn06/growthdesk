import { useState, type KeyboardEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPost, type ApiError } from '../../lib/api'
import { verdictTone, ws } from '../../lib/crm'
import {
  maxBody, messageChannelLabel, shortTime, type ConversationView, type MessageChannel, type ReplyResult,
} from '../../lib/inbox'
import { Button, Chip, ErrorNote, fieldClass } from '../ui'

/** Pick where to answer: where they last wrote, unless that is blocked and another channel is open. */
function startChannel(view: ConversationView): MessageChannel {
  const last = view.replyOptions.find(o => o.channel === view.conversation.lastChannel)
  if (last && last.verdict !== 'Blocked') return last.channel
  return view.replyOptions.find(o => o.verdict === 'Allowed')?.channel
    ?? view.replyOptions.find(o => o.verdict === 'Deferred')?.channel
    ?? view.conversation.lastChannel
}

const resultText = (r: ReplyResult) =>
  r.verdict === 'Allowed' ? `${messageChannelLabel[r.message.channel]} reply accepted. Its status shows in the thread.`
    : r.verdict === 'Deferred' ? `Held until ${r.notBefore ? shortTime(r.notBefore) : 'texting hours'}: ${r.reason}`
      : `Not sent: ${r.reason}`

/** Day 7: the reply box. Every channel shows what the Day 5 send check would do with a message right now. */
export function ReplyBox({ slug, view, canEdit }: { slug: string; view: ConversationView; canEdit: boolean }) {
  const qc = useQueryClient()
  const [channel, setChannel] = useState<MessageChannel>(() => startChannel(view))
  const [body, setBody] = useState('')
  const [subject, setSubject] = useState('')
  const [last, setLast] = useState<ReplyResult | null>(null)
  const id = view.conversation.id

  const send = useMutation({
    mutationFn: () => apiPost<ReplyResult>(ws(slug, `/inbox/conversations/${id}/reply`),
      { channel, body, subject: channel === 'Email' && subject.trim() ? subject.trim() : undefined }),
    onSuccess: r => {
      setLast(r)
      if (r.verdict !== 'Blocked') { setBody(''); setSubject('') }
      qc.invalidateQueries({ queryKey: ['conversation', slug, id] })
      qc.invalidateQueries({ queryKey: ['inbox'] })
    },
  })

  if (!canEdit) return <p className="border-t border-line px-4 py-3 text-sm text-muted">Your role in this workspace is read-only, so you can't reply.</p>

  const option = view.replyOptions.find(o => o.channel === channel)
  const max = maxBody(channel)
  const blocked = option?.verdict === 'Blocked'
  const canSend = !blocked && body.trim().length > 0 && body.length <= max && !send.isPending
  const onKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey) && canSend) { e.preventDefault(); send.mutate() }
  }
  const error = send.error as ApiError | null

  return (
    <form className="space-y-2 border-t border-line bg-surface px-3 py-3 sm:px-4" aria-label="Reply"
      onSubmit={e => { e.preventDefault(); if (canSend) send.mutate() }}>
      <div className="flex flex-wrap items-center gap-2">
        <label className="sr-only" htmlFor="reply-channel">Reply by</label>
        <select id="reply-channel" value={channel} className="rounded-lg border border-line bg-surface px-2 py-1.5 text-sm"
          onChange={e => { setChannel(e.target.value as MessageChannel); setLast(null); send.reset() }}>
          {view.replyOptions.map(o => (
            <option key={o.channel} value={o.channel}>{messageChannelLabel[o.channel]} · {o.verdict}</option>
          ))}
        </select>
        {option && <Chip tone={verdictTone[option.verdict]}>{option.verdict}</Chip>}
        {option && <span className="min-w-0 flex-1 text-label text-muted">{option.reason}</span>}
      </div>
      {channel === 'Email' && (
        <input className={fieldClass} value={subject} onChange={e => setSubject(e.target.value)} maxLength={200}
          placeholder="Subject (leave empty to answer with Re: their subject)" aria-label="Subject" />
      )}
      <textarea className={`${fieldClass} min-h-20 resize-y`} rows={3} value={body} onChange={e => setBody(e.target.value)} onKeyDown={onKey}
        disabled={blocked} aria-label="Message"
        placeholder={blocked ? 'This channel is blocked for this contact right now. Choose another channel above.' : `Write your ${messageChannelLabel[channel]} reply…`} />
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className={`text-label ${body.length > max ? 'text-bad' : 'text-muted'}`}>
          {body.length.toLocaleString()} / {max.toLocaleString()} · Ctrl+Enter to send
        </span>
        <Button type="submit" disabled={!canSend}>{send.isPending ? 'Sending…' : option?.verdict === 'Deferred' ? 'Queue reply' : 'Send reply'}</Button>
      </div>
      {last && <p role="status" className={`text-sm ${last.verdict === 'Blocked' ? 'text-bad' : last.verdict === 'Deferred' ? 'text-warn' : 'text-ok'}`}>{resultText(last)}</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </form>
  )
}
