import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPutAction, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { hourLabel } from '../lib/bookings'
import { reportDays } from '../lib/assistant'
import { channels, maxFacts, maxSlots, videoOnly, type ContentSlot, type ContentView } from '../lib/content'
import { Button, Card, EmptyState, ErrorNote, fieldClass } from './ui'

const dayName = (d: number) => reportDays.find(([n]) => n === d)?.[1] ?? ''

/** Day 33: the slots that come back every week, and the facts the AI may use. Managers change them. */
export function ContentSetup({ v, info }: { v: ContentView; info: WorkspaceInfo }) {
  return (
    <div className="grid gap-5 lg:grid-cols-2">
      <Rhythm v={v} info={info} />
      <Facts v={v} info={info} />
    </div>
  )
}

function useSave(info: WorkspaceInfo, onDone: () => void) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: { facts?: string; slots?: ContentSlot[] }) => apiPutAction(ws(info.slug, '/content/settings'), body),
    onSuccess: () => { onDone(); return qc.invalidateQueries({ queryKey: ['content', info.slug] }) },
  })
}

function Rhythm({ v, info }: { v: ContentView; info: WorkspaceInfo }) {
  const [rows, setRows] = useState<ContentSlot[] | null>(null)
  const save = useSave(info, () => setRows(null))
  const error = save.error as ApiError | null
  const change = (i: number, c: Partial<ContentSlot>) => setRows(r => r!.map((x, n) => {
    if (n !== i) return x
    const next = { ...x, ...c }
    return videoOnly(next.channel) ? { ...next, format: 'Video' } : next
  }))
  const select = 'min-w-0 rounded-lg border border-line bg-surface px-2 py-1.5'
  return (
    <Card title="Weekly rhythm">
      <div className="space-y-3 text-sm">
        {!rows && v.slots.length === 0 && <EmptyState title="No slots yet" hint="A slot is a day, an hour, a channel and a theme that come back every week." />}
        {!rows && v.slots.length > 0 && (
          <ul className="divide-y divide-line">
            {v.slots.map(s => (
              <li key={s.id} className="py-2">
                <p className="font-medium break-words">{s.theme}</p>
                <p className="text-label text-muted">{dayName(s.day)}, {hourLabel(s.hour)} · {s.channel} {s.format.toLowerCase()}{s.language === 'ar' && ' · Arabic'}</p>
              </li>
            ))}
          </ul>
        )}
        {rows && (
          <form className="space-y-3" onSubmit={e => { e.preventDefault(); save.mutate({ slots: rows }) }}>
            {rows.map((s, i) => (
              <div key={s.id ?? `new-${i}`} role="group" aria-label={`Slot ${i + 1}`} className="space-y-2 rounded-lg border border-line p-3">
                <div className="flex flex-wrap gap-2">
                  <select aria-label="Day" className={select} value={s.day} onChange={e => change(i, { day: Number(e.target.value) })}>
                    {reportDays.map(([d, name]) => <option key={d} value={d}>{name}</option>)}
                  </select>
                  <select aria-label="Hour" className={select} value={s.hour} onChange={e => change(i, { hour: Number(e.target.value) })}>
                    {Array.from({ length: 17 }, (_, n) => n + 6).map(h => <option key={h} value={h}>{hourLabel(h)}</option>)}
                  </select>
                  <select aria-label="Channel" className={select} value={s.channel} onChange={e => change(i, { channel: e.target.value })}>
                    {channels.map(c => <option key={c}>{c}</option>)}
                  </select>
                  <select aria-label="Format" className={select} value={s.format} disabled={videoOnly(s.channel)} onChange={e => change(i, { format: e.target.value })}>
                    <option>Post</option><option>Video</option>
                  </select>
                  <select aria-label="Language" className={select} value={s.language} onChange={e => change(i, { language: e.target.value })}>
                    <option value="en">English</option><option value="ar">Arabic</option>
                  </select>
                </div>
                <div className="flex gap-2">
                  <input aria-label="Theme" className={fieldClass} value={s.theme} minLength={5} maxLength={200} required placeholder="Theme, such as “A question sellers often ask”" onChange={e => change(i, { theme: e.target.value })} />
                  <Button type="button" variant="quiet" aria-label={`Remove slot ${i + 1}`} onClick={() => setRows(r => r!.filter((_, n) => n !== i))}>Remove</Button>
                </div>
              </div>
            ))}
            <Button type="button" variant="quiet" disabled={rows.length >= maxSlots}
              onClick={() => setRows(r => [...r!, { id: null, day: 1, hour: 9, channel: 'Instagram', format: 'Post', language: 'en', theme: '' }])}>Add a slot</Button>
            <p className="text-label text-muted">Weeks that are planned already stay as they are.</p>
            {error && <ErrorNote message={error.message} details={error.details} />}
            <div className="flex gap-2">
              <Button type="submit" disabled={save.isPending}>Save rhythm</Button>
              <Button type="button" variant="quiet" onClick={() => { save.reset(); setRows(null) }}>Cancel</Button>
            </div>
          </form>
        )}
        {!rows && info.canManage && <Button variant="quiet" onClick={() => setRows(v.slots)}>Change the rhythm</Button>}
      </div>
    </Card>
  )
}

function Facts({ v, info }: { v: ContentView; info: WorkspaceInfo }) {
  const [text, setText] = useState<string | null>(null)
  const save = useSave(info, () => setText(null))
  const error = save.error as ApiError | null
  return (
    <Card title="What the AI may say about the business">
      <div className="space-y-3 text-sm">
        {text === null
          ? (v.facts ? <p className="whitespace-pre-wrap break-words">{v.facts}</p> : <EmptyState title="No facts yet" hint="Without them the AI writes nothing. Say what you offer, your prices and your opening times, in plain sentences." />)
          : (
            <form className="space-y-3" onSubmit={e => { e.preventDefault(); save.mutate({ facts: text }) }}>
              <textarea aria-label="Facts about the business" className={fieldClass} rows={12} value={text} maxLength={maxFacts} onChange={e => setText(e.target.value)} />
              <p className="text-label text-muted">{text.length} of {maxFacts} characters</p>
              {error && <ErrorNote message={error.message} details={error.details} />}
              <div className="flex gap-2">
                <Button type="submit" disabled={save.isPending}>Save facts</Button>
                <Button type="button" variant="quiet" onClick={() => { save.reset(); setText(null) }}>Cancel</Button>
              </div>
            </form>
          )}
        {text === null && <p className="text-label text-muted">A price, an offer or a time that isn't here holds a draft back. Names of active products in the store are added by themselves.</p>}
        {text === null && info.canManage && <Button variant="quiet" onClick={() => setText(v.facts)}>Change the facts</Button>}
      </div>
    </Card>
  )
}
