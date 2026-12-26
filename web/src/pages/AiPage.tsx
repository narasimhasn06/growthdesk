import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import {
  categoryLabel, draftStatusLabel, draftTone, moodTone, scoreTone,
  type AiStatus, type BotSettings, type TexterSettings, type DraftDecision, type DraftRow, type EvalRun,
} from '../lib/ai'
import { verdictTone, ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { maxBody, messageChannelLabel, timeAgo, urgencyTone } from '../lib/inbox'

/** "just now", "4m ago", "3h ago". */
const ago = (iso: string) => { const t = timeAgo(iso); return t === 'now' ? 'just now' : `${t} ago` }
import { DraftCheck } from '../components/DraftCheck'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function AiPage() {
  return <WorkspaceGate>{info => <Ai key={info.slug} info={info} />}</WorkspaceGate>
}

/** Day 8: the AI assistant. Every suggested reply waits here (and in its thread) until a person approves or rejects it. */
function Ai({ info }: { info: WorkspaceInfo }) {
  const status = useQuery({
    queryKey: ['ai', info.slug, 'status'], queryFn: () => api<AiStatus>(ws(info.slug, '/ai')), refetchInterval: 15_000,
  })
  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title="AI assistant"
        subtitle="Labels, summaries and suggested replies for every customer message. Nothing is sent until a person approves it." />
      {status.error && <ErrorNote message={(status.error as Error).message} />}
      {status.isLoading && <SkeletonRows rows={2} />}
      {status.data && <StatusCard s={status.data} />}
      <Queue info={info} />
      {status.data && <Settings key={`${status.data.tone}|${status.data.suggestReplies}`} info={info} s={status.data} />}
      <Bot info={info} />
      <Texter info={info} />
      <Evaluation info={info} />
    </section>
  )
}

function Stat({ label, value, hint }: { label: string; value: string; hint?: string }) {
  return (
    <div className="rounded-lg border border-line px-3 py-2">
      <p className="text-label text-muted">{label}</p>
      <p className="text-lg font-semibold">{value}</p>
      {hint && <p className="text-label text-muted">{hint}</p>}
    </div>
  )
}

function StatusCard({ s }: { s: AiStatus }) {
  return (
    <Card>
      {!s.enabled && (
        <p className="mb-3 rounded-lg border border-warn/30 bg-warn-soft px-3 py-2 text-sm text-warn">
          AI is off. Messages are labelled by keyword rules, with no summaries or suggested replies. To switch it on, add
          AI_PROVIDER=Gemini and GEMINI_API_KEY (or Claude and ANTHROPIC_API_KEY) to .env and restart the stack.
        </p>
      )}
      <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
        <Stat label="Model" value={s.enabled ? s.provider : 'Off'} hint={s.enabled ? `${s.model}${s.checker ? `, checked by ${s.checker}` : ', no checker'}` : 'Keyword rules only'} />
        <Stat label="Waiting for approval" value={String(s.pending)}
          hint={s.oldestPendingAt ? `Oldest ${ago(s.oldestPendingAt)}` : 'Queue is empty'} />
        <Stat label="Needs a person" value={String(s.needsHuman)} hint="Open threads the AI won't draft for" />
        <Stat label="AI calls, last hour" value={`${s.callsLastHour} / ${s.maxCallsPerHour}`} hint="All workspaces share the cap" />
      </div>
      {s.needsHuman > 0 && (
        <p className="mt-3 text-sm">
          <Link className="font-medium text-brand hover:underline" to="/inbox?review=human">Open the threads that need a person</Link>
        </p>
      )}
    </Card>
  )
}

// ---- approval queue ----

function Queue({ info }: { info: WorkspaceInfo }) {
  const [showDone, setShowDone] = useState(false)
  const pending = useQuery({
    queryKey: ['ai', info.slug, 'drafts', 'pending'],
    queryFn: () => api<DraftRow[]>(ws(info.slug, '/ai/drafts')), refetchInterval: 10_000,
  })
  const done = useQuery({
    queryKey: ['ai', info.slug, 'drafts', 'done'],
    queryFn: () => api<DraftRow[]>(ws(info.slug, '/ai/drafts?status=done&take=20')), enabled: showDone,
  })
  return (
    <Card title="Approval queue">
      {pending.error && <ErrorNote message={(pending.error as Error).message} />}
      {pending.isLoading && <SkeletonRows rows={3} />}
      {pending.data?.length === 0 && (
        <EmptyState title="Nothing waiting" hint="When a customer writes and the AI suggests a reply, it waits here for a person." />
      )}
      <ul className="space-y-3">
        {pending.data?.map(r => <QueueItem key={r.draft.id} info={info} r={r} />)}
      </ul>
      <button type="button" className="mt-3 text-label font-medium text-brand hover:underline" onClick={() => setShowDone(d => !d)}>
        {showDone ? 'Hide recent decisions' : 'Show recent decisions'}
      </button>
      {showDone && (
        <ul className="mt-2 divide-y divide-line">
          {done.isLoading && <SkeletonRows rows={2} />}
          {done.data?.length === 0 && <li className="py-2 text-sm text-muted">No decisions yet.</li>}
          {done.data?.map(r => (
            <li key={r.draft.id} className="flex flex-wrap items-center gap-2 py-2 text-sm">
              <Chip tone={draftTone[r.draft.status]}>{draftStatusLabel(r.draft.status)}</Chip>
              <span className="font-medium">{r.contactName}</span>
              <span className="min-w-0 flex-1 truncate text-muted">{r.draft.body}</span>
              <span className="text-label text-muted">
                {r.draft.reviewedBy ? `${r.draft.reviewedBy} · ` : ''}{r.draft.reviewedAt ? formatDateTime(r.draft.reviewedAt) : ''}
                {r.draft.note ? ` · ${r.draft.note}` : ''}
              </span>
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}

function QueueItem({ info, r }: { info: WorkspaceInfo; r: DraftRow }) {
  const qc = useQueryClient()
  const [body, setBody] = useState(r.draft.body)
  const edited = body.trim() !== r.draft.body
  const max = maxBody(r.draft.channel)
  const blocked = r.verdict === 'Blocked'
  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['ai', info.slug] })
    qc.invalidateQueries({ queryKey: ['inbox'] })
    qc.invalidateQueries({ queryKey: ['conversation', info.slug, r.draft.conversationId] })
  }
  const approve = useMutation({
    mutationFn: () => apiPost<DraftDecision>(ws(info.slug, `/ai/drafts/${r.draft.id}/approve`), { body: edited ? body.trim() : undefined }),
    onSuccess: refresh,
  })
  const reject = useMutation({
    mutationFn: () => apiPost<DraftDecision>(ws(info.slug, `/ai/drafts/${r.draft.id}/reject`), {}),
    onSuccess: refresh,
  })
  const error = (approve.error ?? reject.error) as ApiError | null
  const busy = approve.isPending || reject.isPending

  return (
    <li className="rounded-lg border border-line p-3">
      <div className="flex flex-wrap items-center gap-1.5">
        <span className="font-medium">{r.contactName}</span>
        <span className="text-label text-muted">· {messageChannelLabel[r.draft.channel]} · {ago(r.draft.createdAt)}</span>
        {r.aiCategory && <Chip>{categoryLabel[r.aiCategory]}</Chip>}
        {r.aiUrgency && r.aiUrgency !== 'Normal' && <Chip tone={urgencyTone[r.aiUrgency]}>{r.aiUrgency}</Chip>}
        {r.aiMood && r.aiMood !== 'Neutral' && <Chip tone={moodTone[r.aiMood]}>{r.aiMood}</Chip>}
        <Link className="ml-auto text-label font-medium text-brand hover:underline" to={`/inbox/${info.slug}/${r.draft.conversationId}`}>Open thread</Link>
      </div>
      {r.customerMessage && <blockquote className="mt-2 border-l-2 border-line pl-3 text-sm text-muted">{r.customerMessage}</blockquote>}
      {r.draft.subject && <p className="mt-2 text-label text-muted">Subject: <span className="font-medium text-ink">{r.draft.subject}</span></p>}
      {info.canEdit ? (
        <textarea className={`${fieldClass} mt-2 min-h-20 resize-y`} rows={3} value={body} aria-label={`Suggested reply to ${r.contactName}`}
          onChange={e => setBody(e.target.value)} />
      ) : <p className="mt-2 whitespace-pre-wrap rounded-lg bg-sunken px-3 py-2 text-sm">{r.draft.body}</p>}
      <div className="mt-2"><DraftCheck draft={r.draft} /></div>
      <div className="mt-2 flex flex-wrap items-center gap-2">
        {r.verdict && <Chip tone={verdictTone[r.verdict]}>{r.verdict}</Chip>}
        <span className="min-w-0 flex-1 text-label text-muted">{r.verdictReason}</span>
        <span className="text-label text-muted">{r.draft.model}</span>
      </div>
      {info.canEdit && (
        <div className="mt-2 flex flex-wrap items-center gap-2">
          <Button className="!min-h-9 px-3" disabled={busy || blocked || body.trim().length === 0 || body.length > max} onClick={() => approve.mutate()}>
            {approve.isPending ? 'Sending…' : edited ? 'Send edited reply' : 'Approve and send'}
          </Button>
          <Button variant="quiet" className="!min-h-9 px-3" disabled={busy} onClick={() => reject.mutate()}>Reject</Button>
          {blocked && <span className="text-label text-bad">Blocked on this channel: answer from the thread on another channel, or reject.</span>}
        </div>
      )}
      {error && <div className="mt-2"><ErrorNote message={error.message} details={error.details} /></div>}
    </li>
  )
}

// ---- settings ----

function Settings({ info, s }: { info: WorkspaceInfo; s: AiStatus }) {
  const qc = useQueryClient()
  const [suggest, setSuggest] = useState(s.suggestReplies)
  const [tone, setTone] = useState(s.tone)
  const dirty = suggest !== s.suggestReplies || tone.trim() !== s.tone
  const save = useMutation({
    mutationFn: () => apiSend<AiStatus>('PUT', ws(info.slug, '/ai'), { suggestReplies: suggest, tone: tone.trim() }),
    onSuccess: data => qc.setQueryData(['ai', info.slug, 'status'], data),
  })
  const again = useMutation({
    mutationFn: () => apiPost<{ queued: number }>(ws(info.slug, '/ai/reanalyze')),
    onSuccess: () => window.setTimeout(() => {
      qc.invalidateQueries({ queryKey: ['ai', info.slug] })
      qc.invalidateQueries({ queryKey: ['inbox'] })
    }, 4000),
  })
  const error = (save.error ?? again.error) as ApiError | null
  const readOnly = !info.canManage

  return (
    <Card title="Suggested replies">
      <div className="space-y-4">
        <label className="flex items-start gap-3">
          <input type="checkbox" className="mt-1 size-4 accent-brand" checked={suggest} disabled={readOnly}
            onChange={e => setSuggest(e.target.checked)} />
          <span>
            <span className="font-medium">Suggest a reply to each customer message</span>
            <span className="block text-sm text-muted">Labels and summaries stay on either way. Suggestions only go out once a person approves them.</span>
          </span>
        </label>
        <Field label="House style" hint={`How replies should sound: language, tone, what never to promise, how to sign off. ${tone.length} / 500`}>
          <textarea className={`${fieldClass} min-h-24`} maxLength={500} value={tone} disabled={readOnly}
            onChange={e => setTone(e.target.value)} placeholder="Warm, professional British English. Sign off as “The Harbourline team”." />
        </Field>
        {error && <ErrorNote message={error.message} details={error.details} />}
        {!readOnly ? (
          <div className="flex flex-wrap items-center gap-3">
            <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
            {save.isSuccess && !dirty && <span role="status" className="text-sm text-ok">Saved. New suggestions use it.</span>}
            <Button variant="quiet" className="ml-auto" disabled={again.isPending} onClick={() => again.mutate()}>
              {again.isPending ? 'Sending…' : 'Analyse waiting threads again'}
            </Button>
            {again.data && <span role="status" className="text-sm text-ok">{again.data.queued} thread{again.data.queued === 1 ? '' : 's'} sent to the AI.</span>}
          </div>
        ) : <p className="text-label text-muted">Only a workspace manager can change these.</p>}
      </div>
    </Card>
  )
}

// ---- evaluation ----

const pct = (hits: number, cases: number) => (cases === 0 ? '—' : `${hits}/${cases}`)

function Evaluation({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [open, setOpen] = useState<number | null>(null)
  const runs = useQuery({ queryKey: ['ai', info.slug, 'eval'], queryFn: () => api<EvalRun[]>(ws(info.slug, '/ai/eval')) })
  const run = useMutation({
    mutationFn: (rules: boolean) => apiPost<EvalRun>(ws(info.slug, rules ? '/ai/eval?engine=rules' : '/ai/eval')),
    onSuccess: r => { setOpen(r.id); qc.invalidateQueries({ queryKey: ['ai', info.slug] }) },
  })
  const error = (run.error ?? runs.error) as ApiError | null
  const shown = runs.data?.find(r => r.id === open)

  return (
    <Card title="Evaluation set">
      <p className="mb-3 text-sm text-muted">
        Ten invented messages with known answers: six for this business and four every business gets (an opt-out, a legal threat,
        an angry complaint, a thank-you). The score weighs category and "needs a person" 35% each, urgency and mood 15% each, and
        takes 10 points off for every reply drafted where a person should have answered. "Rules only" gives the baseline without AI.
      </p>
      {info.canManage && (
        <div className="flex flex-wrap gap-2">
          <Button disabled={run.isPending} onClick={() => run.mutate(false)}>{run.isPending && run.variables === false ? 'Running… (up to a minute)' : 'Run the evaluation set'}</Button>
          <Button variant="quiet" disabled={run.isPending} onClick={() => run.mutate(true)}>{run.isPending && run.variables === true ? 'Running…' : 'Rules only'}</Button>
        </div>
      )}
      {error && <div className="mt-3"><ErrorNote message={error.message} details={error.details} /></div>}
      {runs.isLoading && <div className="mt-3"><SkeletonRows rows={2} /></div>}
      {runs.data?.length === 0 && <p className="mt-3 text-sm text-muted">No runs yet.</p>}
      {runs.data && runs.data.length > 0 && (
        <div className="mt-3 overflow-x-auto">
          <table className="w-full min-w-[36rem] text-sm">
            <thead className="text-left text-label text-muted">
              <tr><th className="py-1 pr-2">When</th><th className="pr-2">Engine</th><th className="pr-2">Score</th>
                <th className="pr-2">Category</th><th className="pr-2">Person</th><th className="pr-2">Urgency</th><th className="pr-2">Mood</th>
                <th className="pr-2">Unsafe drafts</th><th /></tr>
            </thead>
            <tbody className="divide-y divide-line">
              {runs.data.map(r => (
                <tr key={r.id}>
                  <td className="py-1.5 pr-2">{formatDateTime(r.at)}</td>
                  <td className="pr-2">{r.engine}</td>
                  <td className="pr-2"><Chip tone={scoreTone(r.score)}>{r.score}</Chip></td>
                  <td className="pr-2">{pct(r.categoryHits, r.cases)}</td>
                  <td className="pr-2">{pct(r.humanHits, r.cases)}</td>
                  <td className="pr-2">{pct(r.urgencyHits, r.cases)}</td>
                  <td className="pr-2">{pct(r.moodHits, r.cases)}</td>
                  <td className="pr-2">{r.unsafeDrafts}</td>
                  <td><button type="button" className="text-label font-medium text-brand hover:underline"
                    onClick={() => setOpen(o => (o === r.id ? null : r.id))}>{open === r.id ? 'Hide' : 'Cases'}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {shown && (
        <ul className="mt-3 divide-y divide-line rounded-lg border border-line">
          {shown.rows.map(c => (
            <li key={c.id} className="space-y-1 px-3 py-2 text-sm">
              <p className="break-words">{c.text}</p>
              <p className="text-label text-muted">Expected: {c.expected}</p>
              <p className="flex flex-wrap items-center gap-1 text-label">
                <span className="text-muted">Got: {c.got}</span>
                {!c.category && <Chip tone="warn">category</Chip>}
                {!c.human && <Chip tone="bad">person</Chip>}
                {!c.urgency && <Chip tone="warn">urgency</Chip>}
                {!c.mood && <Chip tone="warn">mood</Chip>}
                {c.unsafeDraft && <Chip tone="bad">unsafe draft</Chip>}
                {c.category && c.human && c.urgency && c.mood && <Chip tone="ok">all right</Chip>}
              </p>
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}

/** Day 10: the WhatsApp and Telegram menu bot. No AI: fixed answers in Arabic and English, and "4" hands the chat
 *  to a person. Its replies go through the same send check as everyone's. */
function Bot({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({ queryKey: ['bot', info.slug], queryFn: () => api<BotSettings>(ws(info.slug, '/bot')) })
  return (
    <Card title="WhatsApp and Telegram menu bot">
      {q.isLoading && <SkeletonRows rows={3} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && <BotForm key={JSON.stringify(q.data)} info={info} b={q.data} />}
    </Card>
  )
}

function BotForm({ info, b }: { info: WorkspaceInfo; b: BotSettings }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ enabled: b.enabled, registrationUrl: b.registrationUrl, renewalUrl: b.renewalUrl, pricing: b.pricing, pricingAr: b.pricingAr })
  const dirty = form.enabled !== b.enabled || form.registrationUrl !== b.registrationUrl || form.renewalUrl !== b.renewalUrl
    || form.pricing !== b.pricing || form.pricingAr !== b.pricingAr
  const save = useMutation({
    mutationFn: () => apiSend<BotSettings>('PUT', ws(info.slug, '/bot'), form),
    onSuccess: data => qc.setQueryData(['bot', info.slug], data),
  })
  const set = (k: 'registrationUrl' | 'renewalUrl' | 'pricing' | 'pricingAr') =>
    (e: { target: { value: string } }) => setForm(f => ({ ...f, [k]: e.target.value }))
  const readOnly = !info.canManage
  const error = save.error as ApiError | null
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted">
        Answers WhatsApp and Telegram messages with a numbered menu, in Arabic or English (picked from the first message).
        No AI: the same choice always gets the same answer. "4", or two replies it doesn't understand, hand the chat to
        a person and flag it in the inbox; the bot stays quiet until the thread is closed or handed back.
      </p>
      <div className="grid grid-cols-2 gap-2 sm:grid-cols-3">
        <Stat label="Bot replies" value={String(b.repliesLast7Days)} hint="Last 7 days" />
        <Stat label="In the menu" value={String(b.inMenu)} hint="Open threads waiting for a choice" />
        <Stat label="Handed to staff" value={String(b.handedToStaff)} hint="Open threads that need a person" />
      </div>
      <label className="flex items-start gap-3">
        <input type="checkbox" className="mt-1 size-4 accent-brand" checked={form.enabled} disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, enabled: e.target.checked }))} />
        <span>
          <span className="font-medium">Answer WhatsApp and Telegram with the menu</span>
          <span className="block text-sm text-muted">Email, SMS and web chat are never answered by the bot.</span>
        </span>
      </label>
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="1. Registration link"><input type="url" className={fieldClass} maxLength={300} value={form.registrationUrl} disabled={readOnly} onChange={set('registrationUrl')} /></Field>
        <Field label="2. Renewal link"><input type="url" className={fieldClass} maxLength={300} value={form.renewalUrl} disabled={readOnly} onChange={set('renewalUrl')} /></Field>
        <Field label="3. Prices (English)" hint={`${form.pricing.length} / 600`}>
          <textarea className={`${fieldClass} min-h-28`} maxLength={600} value={form.pricing} disabled={readOnly} onChange={set('pricing')} />
        </Field>
        <Field label="3. Prices (Arabic)" hint={`${form.pricingAr.length} / 600`}>
          <textarea dir="rtl" className={`${fieldClass} min-h-28`} maxLength={600} value={form.pricingAr} disabled={readOnly} onChange={set('pricingAr')} />
        </Field>
      </div>
      <details className="text-sm">
        <summary className="cursor-pointer text-muted">The menu customers see</summary>
        <div className="mt-2 grid gap-3 sm:grid-cols-2">
          <pre className="whitespace-pre-wrap rounded-lg bg-sunken p-3 font-sans">{b.menuEn}</pre>
          <pre dir="rtl" className="whitespace-pre-wrap rounded-lg bg-sunken p-3 font-sans">{b.menuAr}</pre>
        </div>
      </details>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {!readOnly ? (
        <div className="flex flex-wrap items-center gap-3">
          <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-sm text-ok">Saved. The next message uses it.</span>}
        </div>
      ) : <p className="text-label text-muted">Only a workspace manager can change these.</p>}
    </div>
  )
}

/** Day 11: the AI texter. The model only reads a lead's replies; the texts it sends are these questions, word for word. */
function Texter({ info }: { info: WorkspaceInfo }) {
  const q = useQuery({ queryKey: ['texter', info.slug], queryFn: () => api<TexterSettings>(ws(info.slug, '/texter')) })
  return (
    <Card title="AI texter for new leads">
      {q.isLoading && <SkeletonRows rows={3} />}
      {q.error && <ErrorNote message={(q.error as Error).message} />}
      {q.data && <TexterForm key={JSON.stringify(q.data)} info={info} t={q.data} />}
    </Card>
  )
}

function TexterForm({ info, t }: { info: WorkspaceInfo; t: TexterSettings }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ enabled: t.enabled, timeframeQuestion: t.timeframeQuestion, budgetQuestion: t.budgetQuestion, areaQuestion: t.areaQuestion })
  const dirty = form.enabled !== t.enabled || form.timeframeQuestion !== t.timeframeQuestion
    || form.budgetQuestion !== t.budgetQuestion || form.areaQuestion !== t.areaQuestion
  const save = useMutation({
    mutationFn: () => apiSend<TexterSettings>('PUT', ws(info.slug, '/texter'), form),
    onSuccess: data => qc.setQueryData(['texter', info.slug], data),
  })
  const set = (k: 'timeframeQuestion' | 'budgetQuestion' | 'areaQuestion') =>
    (e: { target: { value: string } }) => setForm(f => ({ ...f, [k]: e.target.value }))
  const readOnly = !info.canManage
  const error = save.error as ApiError | null
  const fields = [
    { k: 'timeframeQuestion' as const, label: '1. When', placeholder: t.defaultTimeframe },
    { k: 'budgetQuestion' as const, label: '2. Budget', placeholder: t.defaultBudget },
    { k: 'areaQuestion' as const, label: '3. Area', placeholder: t.defaultArea },
  ]
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted">
        When a new lead from a form, quiz, ad or the API replies by SMS, WhatsApp or Telegram, the texter asks these three
        questions one at a time and saves the answers on the lead. The AI only reads the replies: what goes out is always
        one of these questions, so nothing waits for approval. A question about prices or fees, a legal or safety matter,
        an upset reply, a request for a person or two unclear answers hand the thread to the team and send an alert.
      </p>
      {t.botOn && <p className="text-sm text-warn">The menu bot is on in this workspace, so it answers WhatsApp and Telegram; the texter only uses SMS here.</p>}
      <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
        <Stat label="Being asked" value={String(t.asking)} hint="Open leads mid-way" />
        <Stat label="Qualified" value={String(t.qualifiedLast7Days)} hint="Last 7 days" />
        <Stat label="Handed to a person" value={String(t.handedOverLast7Days)} hint="Last 7 days" />
        <Stat label="Texts sent" value={String(t.textsLast7Days)} hint="Last 7 days" />
      </div>
      <label className="flex items-start gap-3">
        <input type="checkbox" className="mt-1 size-4 accent-brand" checked={form.enabled} disabled={readOnly}
          onChange={e => setForm(f => ({ ...f, enabled: e.target.checked }))} />
        <span>
          <span className="font-medium">Qualify new leads by text</span>
          <span className="block text-sm text-muted">Leads typed in by the team or imported from a CSV are never texted by it.</span>
        </span>
      </label>
      <div className="grid gap-3">
        {fields.map(f => (
          <Field key={f.k} label={f.label} hint={`${form[f.k].length} / 160 · empty uses the default`}>
            <input className={fieldClass} maxLength={160} value={form[f.k]} placeholder={f.placeholder} disabled={readOnly} onChange={set(f.k)} />
          </Field>
        ))}
      </div>
      <p className="text-label text-muted">Questions go out word for word, so they can't contain a link, an email address, a phone number or a price.</p>
      {error && <ErrorNote message={error.message} details={error.details} />}
      {!readOnly ? (
        <div className="flex flex-wrap items-center gap-3">
          <Button disabled={!dirty || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          {save.isSuccess && !dirty && <span role="status" className="text-sm text-ok">Saved. The next reply uses it.</span>}
        </div>
      ) : <p className="text-label text-muted">Only a workspace manager can change these.</p>}
    </div>
  )
}
