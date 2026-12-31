import { useState, type FormEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPost, type ApiError } from '../../lib/api'
import { ws, type WorkspaceInfo } from '../../lib/crm'
import { formatDate } from '../../lib/format'
import { groupBy, packKey, packsKey, type ItemState, type PackItem, type PackView } from '../../lib/packs'
import { Field } from '../WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass } from '../ui'

/** What has to be handed over: only what this client needs. */
export function PackHandover({ v, info }: { v: PackView; info: WorkspaceInfo }) {
  return (
    <div className="space-y-5">
      <p className="text-sm text-muted">{v.pack.done} of {v.pack.items} settled. The list follows the answers{v.choice ? ` and ${v.choice.name}` : ', and changes once a stack is chosen'}. Write down where a key is kept, never the key itself.</p>
      {groupBy(v.checklist).map(([group, items]) => (
        <Card key={group} title={group}>
          <ul aria-label={group} className="divide-y divide-line">{items.map(i => <Item key={i.key} i={i} v={v} info={info} />)}</ul>
        </Card>
      ))}
    </div>
  )
}

function Item({ i, v, info }: { i: PackItem; v: PackView; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [asking, setAsking] = useState<ItemState | null>(null)
  const [note, setNote] = useState('')
  const tick = useMutation({
    mutationFn: (state: ItemState) => apiPost<PackView>(ws(info.slug, `/client-packs/${v.pack.id}/ticks`), { item: i.key, state, note: state === 'Open' ? '' : note }),
    onSuccess: next => { setAsking(null); setNote(''); qc.setQueryData(packKey(info.slug, v.pack.id), next); void qc.invalidateQueries({ queryKey: packsKey(info.slug), exact: true }) },
  })
  return (
    <li className="space-y-2 py-3 text-sm first:pt-0 last:pb-0">
      <div className="flex flex-wrap items-start gap-x-3 gap-y-2">
        <div className="min-w-0 flex-1 basis-64 space-y-0.5">
          <p className="break-words">{i.state !== 'Open' && <span className="mr-2"><Chip tone={i.state === 'Done' ? 'ok' : 'neutral'}>{i.state === 'Done' ? 'Done' : 'Not needed'}</Chip></span>}{i.text}</p>
          {i.state !== 'Open' && <p className="text-label text-muted break-words">{i.note && `${i.note} · `}{i.by}, {formatDate(i.at)}</p>}
        </div>
        {info.canEdit && !asking && (i.state === 'Open'
          ? <div className="flex gap-2"><Button variant="quiet" aria-label={`Done: ${i.text}`} onClick={() => setAsking('Done')}>Done</Button><Button variant="quiet" aria-label={`Not needed: ${i.text}`} onClick={() => setAsking('NotNeeded')}>Not needed</Button></div>
          : <Button variant="quiet" aria-label={`Open again: ${i.text}`} disabled={tick.isPending} onClick={() => tick.mutate('Open')}>Open again</Button>)}
      </div>
      {asking && (
        <form className="space-y-2 rounded-lg bg-sunken p-3" onSubmit={(e: FormEvent) => { e.preventDefault(); tick.mutate(asking) }}>
          <Field label={asking === 'Done' ? i.proof : 'Why isn’t it needed?'}><input className={fieldClass} value={note} maxLength={200} required={asking === 'NotNeeded'} autoFocus onChange={e => setNote(e.target.value)} /></Field>
          <div className="flex gap-2"><Button type="submit" disabled={tick.isPending}>{asking === 'Done' ? 'Mark as done' : 'Mark as not needed'}</Button><Button type="button" variant="quiet" onClick={() => setAsking(null)}>Cancel</Button></div>
        </form>
      )}
      {tick.error && <ErrorNote message={tick.error.message} details={(tick.error as ApiError).details} />}
    </li>
  )
}
