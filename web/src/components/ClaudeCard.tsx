import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete } from '../lib/api'
import { connectionsKey, mcpAddress, type Connection } from '../lib/connect'
import { formatDate, formatDateTime } from '../lib/format'
import { useWorkspace } from '../lib/workspaceContext'
import { Button, Card, Chip, ErrorNote, SkeletonRows } from './ui'

/** Day 30: the address to give to Claude, and the connections this user has made, in every workspace. */
export function ClaudeCard() {
  const qc = useQueryClient()
  const { workspaces } = useWorkspace()
  const [copied, setCopied] = useState(false)
  const list = useQuery({ queryKey: connectionsKey, queryFn: () => api<Connection[]>('/api/oauth/connections') })
  const end = useMutation({
    mutationFn: (id: string) => apiDelete(`/api/oauth/connections/${id}`),
    onSettled: () => qc.invalidateQueries({ queryKey: connectionsKey }),
  })
  const error = (end.error ?? list.error) as Error | null
  const copy = () => navigator.clipboard.writeText(mcpAddress()).then(() => setCopied(true), () => setCopied(false))
  return (
    <Card title="Use GrowthDesk from Claude">
      <div className="space-y-4 text-sm">
        <p>
          In Claude, add a custom connector with this address and sign in here. Claude can then search contacts, read conversations,
          add notes, move leads and write drafts. It can't send a message.
        </p>
        <div className="flex flex-wrap items-center gap-2">
          <code className="min-w-0 break-all rounded-lg bg-sunken px-3 py-2">{mcpAddress()}</code>
          <Button variant="quiet" onClick={copy}>{copied ? 'Copied' : 'Copy'}</Button>
        </div>
        {error && <ErrorNote message={error.message} />}
        {list.isLoading && <SkeletonRows rows={1} />}
        {list.data?.length === 0 && <p className="text-muted">You haven't connected Claude yet.</p>}
        {list.data && list.data.length > 0 && (
          <ul aria-label="Your connections" className="divide-y divide-line">
            {list.data.map(c => (
              <li key={c.id} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 py-2.5">
                <span className="min-w-0 flex-1 basis-60">
                  <span className="flex flex-wrap items-center gap-2 font-medium">
                    {c.clientName} in {workspaces?.find(w => w.slug === c.workspace)?.name ?? c.workspace}
                    <Chip tone={c.canWrite ? 'warn' : 'neutral'}>{c.canWrite ? 'Reads and makes changes' : 'Read only'}</Chip>
                  </span>
                  <span className="block text-label text-muted">
                    Connected {formatDate(c.createdAt)} · {c.lastUsedAt ? `last used ${formatDateTime(c.lastUsedAt)}` : 'not used yet'} · ends {formatDate(c.expiresAt)}
                  </span>
                </span>
                <Button variant="quiet" disabled={end.isPending} onClick={() => end.mutate(c.id)}>Disconnect</Button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </Card>
  )
}
