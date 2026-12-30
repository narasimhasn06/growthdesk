import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiAction, apiBlob, apiDelete, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate } from '../lib/format'
import { clipLimits, clock, cutlistName, type Clip, type ClipVideo, type ClipVideoList, type ClipVideoView } from '../lib/clips'
import { ClipCard, ClipForm } from './ClipCard'
import { CopyButton } from './CopyButton'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, fieldClass, SkeletonRows } from './ui'

/** Day 34: the long videos of a workspace, by their subtitles, and the short clips chosen from them. */
export function ClipVideos({ info }: { info: WorkspaceInfo }) {
  const [open, setOpen] = useState<string | null>(null)
  const [adding, setAdding] = useState(false)
  const q = useQuery({
    queryKey: ['clip-videos', info.slug], queryFn: () => api<ClipVideoList>(ws(info.slug, '/content/videos')),
    refetchInterval: query => query.state.data?.videos.some(v => v.status === 'Waiting') ? 3_000 : 60_000,
  })
  const v = q.data
  const shown = v?.videos.find(x => x.id === open) ?? v?.videos[0]   // the newest one is open from the start
  if (q.isLoading) return <SkeletonRows rows={4} />
  if (!v) return <ErrorNote message={(q.error as Error | null)?.message ?? 'The videos could not be loaded.'} />
  return (
    <div className="space-y-5">
      {!v.aiOn && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">AI is off. You can still add a video and choose the clips yourself.</p>}
      {info.canManage && !adding && <Button onClick={() => setAdding(true)}>Add a video</Button>}
      {adding && <AddVideo info={info} onClose={() => setAdding(false)} onAdded={id => { setAdding(false); setOpen(id) }} />}
      {v.videos.length === 0
        ? !adding && <EmptyState title="No videos yet" hint={info.canManage ? 'Add the subtitles of a long video, and the AI chooses the moments that work as short clips.' : 'A manager adds the videos.'} />
        : (
          <>
            {v.videos.length > 1 && (
              <ul aria-label="Videos" className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
                {v.videos.map(x => (
                  <li key={x.id}>
                    <button onClick={() => setOpen(x.id)} aria-pressed={x.id === shown?.id}
                      className={`h-full w-full space-y-1 rounded-lg border bg-surface p-3 text-left text-sm shadow-sm hover:bg-sunken ${x.id === shown?.id ? 'border-brand' : 'border-line'}`}>
                      <span className="block font-medium break-words">{x.title}</span>
                      <span className="block text-label text-muted">{clock(x.seconds * 1000)} · {x.status === 'Waiting' ? 'choosing clips…' : `${x.clips} clips, ${x.approved} approved`}</span>
                    </button>
                  </li>
                ))}
              </ul>
            )}
            {shown && <Video key={shown.id} head={shown} info={info} />}
          </>
        )}
    </div>
  )
}

function AddVideo({ info, onClose, onAdded }: { info: WorkspaceInfo; onClose: () => void; onAdded: (id: string) => void }) {
  const qc = useQueryClient()
  const [title, setTitle] = useState('')
  const [file, setFile] = useState<File | null>(null)
  const add = useMutation({
    mutationFn: async () => {
      if (file!.size > 1_000_000) throw new Error('This file is too large for subtitles. Choose the .srt or .vtt file, not the video.')
      return apiPost<ClipVideo>(ws(info.slug, '/content/videos'), { title, subtitles: await file!.text() })
    },
    onSuccess: async v => { await qc.invalidateQueries({ queryKey: ['clip-videos', info.slug] }); onAdded(v.id) },
  })
  const submit = (e: FormEvent) => { e.preventDefault(); if (file) add.mutate() }
  return (
    <Card title="Add a video">
      <form className="max-w-prose space-y-3" onSubmit={submit}>
        <Field label="Name of the video"><input className={fieldClass} value={title} maxLength={clipLimits.video} required onChange={e => setTitle(e.target.value)} placeholder="Shopify and Razorpay walkthrough" /></Field>
        <Field label="Subtitles" hint="An .srt or .vtt file in English, with full stops. The video itself stays on your computer. The words go to the AI, so don't use a recorded customer call.">
          <input type="file" accept=".srt,.vtt" required className={fieldClass} onChange={e => setFile(e.target.files?.[0] ?? null)} />
        </Field>
        {add.error && <ErrorNote message={add.error.message} details={(add.error as ApiError).details} />}
        <div className="flex gap-2">
          <Button type="submit" disabled={add.isPending}>{add.isPending ? 'Adding…' : 'Add and choose clips'}</Button>
          <Button type="button" variant="quiet" onClick={onClose}>Cancel</Button>
        </div>
      </form>
    </Card>
  )
}

function Video({ head, info }: { head: ClipVideo; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const path = ws(info.slug, `/content/videos/${head.id}`)
  const [adding, setAdding] = useState(false)
  const [wish, setWish] = useState<string | null>(null)
  const [removing, setRemoving] = useState(false)
  // the version is part of the key: when the AI has finished, the list says so and the clips are read again
  const q = useQuery({ queryKey: ['clip-video', info.slug, head.id, head.version], queryFn: () => api<ClipVideoView>(path), placeholderData: before => before })
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: ['clip-video', info.slug, head.id] }), qc.invalidateQueries({ queryKey: ['clip-videos', info.slug] })])
  const pick = useMutation({ mutationFn: () => apiAction(`${path}/pick`, { version: head.version, wish: wish?.trim() || undefined }), onSuccess: () => setWish(null), onSettled: refresh })
  const remove = useMutation({ mutationFn: () => apiDelete(path), onSettled: refresh })
  const download = useMutation({
    mutationFn: async () => {
      const url = URL.createObjectURL(await apiBlob(`${path}/cutlist`))
      const a = document.createElement('a')
      a.href = url
      a.download = cutlistName(head.title)
      a.click()
      setTimeout(() => URL.revokeObjectURL(url), 10_000)
    },
  })
  const v = q.data
  const waiting = head.status === 'Waiting'
  const error = (pick.error ?? remove.error ?? download.error) as ApiError | null
  if (!v) return q.error ? <ErrorNote message={(q.error as Error).message} /> : <SkeletonRows rows={4} />
  const approved = v.clips.filter(c => c.status === 'Approved' || c.status === 'Posted').length
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-start gap-3">
        <div className="min-w-0 flex-1 basis-64">
          <h2 className="text-base font-semibold break-words">{head.title}</h2>
          <p className="text-label text-muted">
            {clock(head.seconds * 1000)} · {v.lines.length} sentences · added by {head.addedBy}, {formatDate(head.createdAt)}
            {head.model && ` · chosen by ${head.model}`}{head.aiCostUsd != null && head.aiCostUsd > 0 && ` · about $${head.aiCostUsd.toFixed(4)}`}
          </p>
        </div>
        {waiting && <Chip tone="info">Choosing clips…</Chip>}
      </div>
      {waiting && <p role="status" className="text-sm text-muted">The AI is reading the subtitles. The clips show up here by themselves, usually within a minute.</p>}
      {head.note && !waiting && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">{head.note}</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
      {info.canManage && !waiting && (
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="quiet" onClick={() => setAdding(a => !a)}>Add a clip</Button>
          {v.aiOn && <Button variant="quiet" onClick={() => setWish(w => w === null ? '' : null)}>Choose again</Button>}
          {removing
            ? (
              <>
                <span className="text-sm">Remove this video and its clips?</span>
                <Button variant="danger" disabled={remove.isPending} onClick={() => remove.mutate()}>Remove</Button>
                <Button variant="quiet" onClick={() => setRemoving(false)}>Keep it</Button>
              </>
            )
            : <Button variant="quiet" onClick={() => setRemoving(true)}>Remove video</Button>}
        </div>
      )}
      {wish !== null && !waiting && (
        <form className="flex flex-wrap items-end gap-2" onSubmit={e => { e.preventDefault(); pick.mutate() }}>
          <div className="min-w-0 flex-1 basis-64">
            <Field label="What are you looking for?" hint="May stay empty. The AI's untouched drafts are replaced; clips you edited, approved or skipped stay.">
              <input className={fieldClass} value={wish} maxLength={300} onChange={e => setWish(e.target.value)} placeholder="Something about recalls" />
            </Field>
          </div>
          <Button type="submit" disabled={pick.isPending}>Choose</Button>
        </form>
      )}
      {adding && (
        <Card title="Add a clip">
          <ClipForm lines={v.lines} first={{ from: 1, to: 2, title: '', hook: '', caption: '', hashtags: '' }}
            save={words => apiPost<Clip>(`${path}/clips`, words)} onDone={() => { setAdding(false); void refresh() }} onCancel={() => setAdding(false)} />
        </Card>
      )}
      {v.clips.length === 0 && !waiting && !adding && <EmptyState title="No clips yet" hint={info.canManage ? 'Have the AI choose again, or add a clip yourself.' : undefined} />}
      {v.clips.length > 0 && <ul aria-label="Clips" className="grid items-start gap-4 lg:grid-cols-2">{v.clips.map(c => <li key={c.id} className="min-w-0"><ClipCard c={c} lines={v.lines} info={info} refresh={refresh} /></li>)}</ul>}
      {v.clips.length > 0 && <MakeThem title={head.title} approved={approved} busy={download.isPending} onDownload={() => download.mutate()} />}
      <details className="rounded-card border border-line bg-surface p-4 text-sm">
        <summary className="cursor-pointer font-medium">The whole transcript</summary>
        <ol className="mt-3 space-y-1">
          {v.lines.map((l, i) => <li key={i} className="grid grid-cols-[2rem_3rem_1fr] gap-2"><span className="text-muted">{i + 1}</span><span className="text-muted">{clock(l.start)}</span><span className="min-w-0 break-words">{l.text}</span></li>)}
        </ol>
      </details>
    </div>
  )
}

/** The last step happens on someone's computer: the cut list and the command that reads it. */
function MakeThem({ title, approved, busy, onDownload }: { title: string; approved: number; busy: boolean; onDownload: () => void }) {
  const command = `python scripts\\clips\\make_clips.py --video "C:\\path\\to\\the-video.mp4" --cutlist "$HOME\\Downloads\\${cutlistName(title)}"`
  return (
    <Card title="Make the clips">
      <div className="space-y-3 text-sm">
        <p>{approved === 0 ? 'Approve at least one clip first.' : `${approved} approved. Download the cut list, then run this in the GrowthDesk folder, with the path of your video in it:`}</p>
        <pre className="overflow-x-auto rounded-lg bg-sunken p-3 text-label"><code>{command}</code></pre>
        <div className="flex flex-wrap gap-2">
          <Button disabled={approved === 0 || busy} onClick={onDownload}>Download cut list</Button>
          <CopyButton label="Copy command" text={command} />
        </div>
        <p className="text-label text-muted">It needs Python and ffmpeg. The clips land in a folder “clips” next to the cut list. Watch each one to the end before you post it.</p>
      </div>
    </Card>
  )
}
