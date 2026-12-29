import { useState, type FormEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { dayLabel, hourLabel } from '../lib/bookings'
import { contentChip, postText, scriptText, seconds, type ContentPost, type ContentScene } from '../lib/content'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass } from './ui'

type Action = 'approve' | 'posted' | 'skip' | 'reopen' | 'rewrite'

/** Day 33: one post of the calendar: its words, what the checks said, and what a manager may do with it. */
export function ContentPostPanel({ p, info, aiOn, onClose }: { p: ContentPost; info: WorkspaceInfo; aiOn: boolean; onClose: () => void }) {
  const qc = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [wish, setWish] = useState<string | null>(null)
  const path = ws(info.slug, `/content/posts/${p.id}`)
  const refresh = () => qc.invalidateQueries({ queryKey: ['content', info.slug] })
  const act = useMutation({
    mutationFn: ({ action, wish }: { action: Action; wish?: string }) => apiPost<ContentPost>(`${path}/${action}`, { version: p.version, wish }),
    onSuccess: () => setWish(null),
    onSettled: refresh,
  })
  const error = act.error as ApiError | null
  const chip = contentChip(p)
  const dir = p.language === 'ar' ? 'rtl' : undefined
  const busy = act.isPending
  const run = (action: Action) => act.mutate({ action })
  return (
    <Card>
      <div className="space-y-4 text-sm">
        <div className="flex flex-wrap items-start gap-3">
          <div className="min-w-0 flex-1 basis-64">
            <h2 className="text-base font-semibold break-words">{p.topic || p.theme}</h2>
            <p className="text-label text-muted">
              {p.channel} {p.format.toLowerCase()} · {dayLabel(p.day)} at {hourLabel(p.hour)}{p.language === 'ar' && ' · Arabic'} · theme: {p.theme}
            </p>
          </div>
          <Chip tone={chip.tone}>{chip.label}</Chip>
          <button className="rounded-lg px-2 py-1 text-muted hover:bg-sunken" onClick={onClose} aria-label="Close the post">✕</button>
        </div>
        {p.problem && p.status !== 'Waiting' && <ErrorNote message={`Held: ${p.problem}`} details={info.canManage ? ['Edit it, or have it written again.'] : undefined} />}
        {p.note && p.status !== 'Waiting' && <p className="rounded-lg bg-warn-soft px-3 py-2 text-warn">{p.note}</p>}
        {p.status === 'Waiting' && <p role="status" className="text-muted">The AI is writing this one. It shows up here by itself.</p>}
        {editing
          ? <EditForm p={p} path={path} onDone={() => { setEditing(false); void refresh() }} onCancel={() => setEditing(false)} />
          : (
            <>
              {p.caption && (
                <div dir={dir} lang={p.language} className="max-w-prose space-y-2 rounded-lg bg-sunken p-3">
                  <p className="whitespace-pre-wrap break-words">{p.caption}</p>
                  {p.hashtags && <p className="text-brand break-words">{p.hashtags}</p>}
                </div>
              )}
              {p.script.length > 0 && <Script p={p} />}
            </>
          )}
        {error && <ErrorNote message={error.message} details={error.details} />}
        {!editing && (
          <div className="flex flex-wrap items-center gap-2">
            {info.canManage && p.status === 'Draft' && p.caption && !p.problem && <Button disabled={busy} onClick={() => run('approve')}>Approve</Button>}
            {info.canManage && p.status === 'Approved' && <Button disabled={busy} onClick={() => run('posted')}>Mark as posted</Button>}
            {p.caption && <CopyButton label="Copy caption" text={postText(p)} />}
            {p.script.length > 0 && <CopyButton label="Copy script" text={scriptText(p)} />}
            {info.canManage && (
              <>
                {(p.status === 'Draft' || p.status === 'Approved') && <Button variant="quiet" disabled={busy} onClick={() => setEditing(true)}>{p.caption ? 'Edit' : 'Write it'}</Button>}
                {p.status === 'Draft' && aiOn && <Button variant="quiet" disabled={busy} onClick={() => setWish(w => w === null ? '' : null)}>Write again</Button>}
                {(p.status === 'Draft' || p.status === 'Approved' || p.status === 'Waiting') && <Button variant="quiet" disabled={busy} onClick={() => run('skip')}>Skip</Button>}
                {(p.status === 'Approved' || p.status === 'Posted' || p.status === 'Skipped') && (
                  <Button variant="quiet" disabled={busy} onClick={() => run('reopen')}>{p.status === 'Posted' ? 'Not posted after all' : 'Back to draft'}</Button>
                )}
              </>
            )}
          </div>
        )}
        {wish !== null && !editing && p.status === 'Draft' && (
          <form className="flex flex-wrap items-end gap-2" onSubmit={e => { e.preventDefault(); act.mutate({ action: 'rewrite', wish: wish.trim() || undefined }) }}>
            <div className="min-w-0 flex-1 basis-64">
              <Field label="What should change?" hint="Leave it empty for another topic. The new text replaces this one.">
                <input className={fieldClass} value={wish} maxLength={300} onChange={e => setWish(e.target.value)} placeholder="Shorter, and mention the free first session" />
              </Field>
            </div>
            <Button type="submit" disabled={busy}>Have it written</Button>
          </form>
        )}
        <p className="text-label text-muted">
          {p.by === 'ai' ? `Written by the AI${p.model ? ` (${p.model})` : ''}` : p.by === 'ai, edited' ? 'Written by the AI, edited by the team' : p.by ? 'Written by the team' : `Planned by ${p.plannedBy}`}
          {p.checkedBy && (p.checkedBy === p.model ? ' · checked by the same model, which is a weaker check: read it closely' : ` · checked by ${p.checkedBy}`)}
          {p.aiCostUsd != null && p.aiCostUsd > 0 && ` · about $${p.aiCostUsd.toFixed(4)}`}
          {p.decidedBy && p.decidedAt && ` · ${p.status.toLowerCase()} by ${p.decidedBy}, ${formatDateTime(p.decidedAt)} your time`}
        </p>
      </div>
    </Card>
  )
}

function Script({ p }: { p: ContentPost }) {
  const dir = p.language === 'ar' ? 'rtl' : undefined
  return (
    <section aria-label="Video script" className="space-y-2">
      <h3 className="font-semibold">Video script · {seconds(p.script)} seconds</h3>
      <ol className="divide-y divide-line rounded-lg border border-line">
        {p.script.map((s, i) => (
          <li key={i} className="grid gap-x-4 gap-y-1 p-3 sm:grid-cols-[4.5rem_1fr_1fr]">
            <span className="text-label font-medium text-muted">{i + 1} · {s.seconds} s</span>
            <span className="break-words">{s.shot}</span>
            <span dir={dir} lang={p.language} className="space-y-1 break-words">
              {s.say && <span className="block">“{s.say}”</span>}
              {s.onScreen && <span className="block text-label font-medium text-muted">{s.onScreen}</span>}
            </span>
          </li>
        ))}
      </ol>
      <p className="hidden text-label text-muted sm:block">Left: what the camera sees. Right: what is said, and below it the words on the screen.</p>
    </section>
  )
}

function CopyButton({ label, text }: { label: string; text: string }) {
  const [state, setState] = useState<'idle' | 'done' | 'failed'>('idle')
  const copy = async () => {
    try { await navigator.clipboard.writeText(text); setState('done') } catch { setState('failed') }
    setTimeout(() => setState('idle'), 2000)
  }
  return <Button variant="quiet" onClick={copy}>{state === 'done' ? 'Copied' : state === 'failed' ? 'Copying was refused' : label}</Button>
}

const emptyScene: ContentScene = { seconds: 5, shot: '', say: '', onScreen: '' }

function EditForm({ p, path, onDone, onCancel }: { p: ContentPost; path: string; onDone: () => void; onCancel: () => void }) {
  const [version] = useState(p.version)   // what this person has read; a change by someone else meanwhile is refused
  const [topic, setTopic] = useState(p.topic || p.theme.slice(0, 160))
  const [caption, setCaption] = useState(p.caption)
  const [hashtags, setHashtags] = useState(p.hashtags)
  const [script, setScript] = useState<ContentScene[]>(p.script.length > 0 || p.format === 'Post' ? p.script : [{ ...emptyScene }, { ...emptyScene, seconds: 10 }])
  const save = useMutation({
    mutationFn: () => apiSend<ContentPost>('PUT', path, { version, topic, caption, hashtags, script }), onSuccess: onDone,
  })
  const error = save.error as ApiError | null
  const scene = (i: number, change: Partial<ContentScene>) => setScript(s => s.map((x, n) => n === i ? { ...x, ...change } : x))
  const dir = p.language === 'ar' ? 'rtl' : undefined
  const submit = (e: FormEvent) => { e.preventDefault(); save.mutate() }
  return (
    <form className="space-y-3" onSubmit={submit}>
      <Field label="Topic"><input className={fieldClass} value={topic} maxLength={160} required onChange={e => setTopic(e.target.value)} /></Field>
      <Field label="Caption" hint={`${caption.length} of ${p.maxCaption} characters`}>
        <textarea className={fieldClass} rows={6} dir={dir} value={caption} maxLength={p.maxCaption} required onChange={e => setCaption(e.target.value)} />
      </Field>
      <Field label="Hashtags" hint="At most 5, with a space between them"><input className={fieldClass} dir={dir} value={hashtags} maxLength={300} onChange={e => setHashtags(e.target.value)} /></Field>
      {p.format === 'Video' && (
        <fieldset className="space-y-3">
          <legend className="mb-1 font-medium">Script · {seconds(script)} seconds (12 to 60)</legend>
          {script.map((s, i) => (
            <div key={i} className="grid gap-2 rounded-lg border border-line p-3 sm:grid-cols-[5rem_1fr_1fr]">
              <label className="text-label text-muted">Seconds
                <input type="number" min={1} max={30} required className={fieldClass} value={s.seconds || ''} onChange={e => scene(i, { seconds: Number(e.target.value) })} />
              </label>
              <label className="text-label text-muted">What is seen
                <textarea rows={2} required maxLength={300} className={fieldClass} value={s.shot} onChange={e => scene(i, { shot: e.target.value })} />
              </label>
              <label className="text-label text-muted">What is said
                <textarea rows={2} maxLength={300} dir={dir} className={fieldClass} value={s.say} onChange={e => scene(i, { say: e.target.value })} />
              </label>
              <label className="text-label text-muted sm:col-span-2">On the screen
                <input maxLength={300} dir={dir} className={fieldClass} value={s.onScreen} onChange={e => scene(i, { onScreen: e.target.value })} />
              </label>
              <Button type="button" variant="quiet" className="self-end" disabled={script.length <= 2} onClick={() => setScript(x => x.filter((_, n) => n !== i))}>Remove scene {i + 1}</Button>
            </div>
          ))}
          <Button type="button" variant="quiet" disabled={script.length >= 8} onClick={() => setScript(s => [...s, { ...emptyScene }])}>Add a scene</Button>
        </fieldset>
      )}
      {p.status === 'Approved' && <p className="text-muted">It becomes a draft again when you save it.</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
      <div className="flex gap-2">
        <Button type="submit" disabled={save.isPending}>Save</Button>
        <Button type="button" variant="quiet" onClick={onCancel}>Cancel</Button>
      </div>
    </form>
  )
}
