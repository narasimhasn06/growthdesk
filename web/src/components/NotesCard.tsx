import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete, apiPost, type ApiError } from '../lib/api'
import { ws, type ContactNote, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import { Button, Card, ErrorNote, SkeletonRows, fieldClass } from './ui'

/** Day 30: the team's notes on a contact. The ones Claude added carry "(Claude)" behind the name. */
export function NotesCard({ info, contactId }: { info: WorkspaceInfo; contactId: string }) {
  const qc = useQueryClient()
  const [text, setText] = useState('')
  const path = ws(info.slug, `/contacts/${contactId}/notes`)
  const key = ['contact', info.slug, contactId, 'notes']
  const refresh = () => qc.invalidateQueries({ queryKey: key })
  const notes = useQuery({ queryKey: key, queryFn: () => api<ContactNote[]>(path) })
  const add = useMutation({ mutationFn: () => apiPost<ContactNote>(path, { body: text }), onSuccess: () => { setText(''); return refresh() } })
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`${path}/${id}`), onSettled: refresh })
  const error = (add.error ?? remove.error ?? notes.error) as ApiError | null
  return (
    <Card title="Notes">
      <div className="space-y-3 text-sm">
        {info.canEdit && (
          <form className="space-y-2" onSubmit={e => { e.preventDefault(); add.mutate() }}>
            <textarea aria-label="New note" className={`${fieldClass} min-h-16`} maxLength={2000} value={text} placeholder="Only the team sees notes."
              onChange={e => setText(e.target.value)} />
            <Button type="submit" variant="quiet" disabled={!text.trim() || add.isPending}>{add.isPending ? 'Saving…' : 'Add note'}</Button>
          </form>
        )}
        {error && <ErrorNote message={error.message} details={error.details} />}
        {notes.isLoading && <SkeletonRows rows={1} />}
        {notes.data?.length === 0 && <p className="text-muted">No notes yet.</p>}
        {notes.data && notes.data.length > 0 && (
          <ul aria-label="Notes" className="divide-y divide-line">
            {notes.data.map(n => (
              <li key={n.id} className="py-2">
                <p dir="auto" className="whitespace-pre-wrap break-words">{n.body}</p>
                <p className="mt-1 flex flex-wrap items-center gap-x-3 text-label text-muted">
                  <span>{n.by} · {formatDateTime(n.at)}</span>
                  {info.canManage && (
                    <button type="button" className="font-medium hover:text-bad hover:underline" disabled={remove.isPending} onClick={() => remove.mutate(n.id)}>Delete</button>
                  )}
                </p>
              </li>
            ))}
          </ul>
        )}
      </div>
    </Card>
  )
}
