import { useState, type ReactNode } from 'react'
import { Navigate, useLocation, useSearchParams } from 'react-router'
import { useMutation, useQuery } from '@tanstack/react-query'
import { api, apiPost } from '../lib/api'
import { readRequest, type ConnectAsk } from '../lib/connect'
import type { WorkspaceCard } from '../lib/crm'
import { useAuth } from '../lib/session'
import { lastWorkspace } from '../lib/workspaceContext'
import { Button, ErrorNote, SkeletonRows, fieldClass } from '../components/ui'

/** Day 30: Claude sends people here to be let in. They choose one workspace and what Claude may do, or say no. */
export default function ConnectPage() {
  const { user, ready } = useAuth()
  const here = useLocation()
  if (!ready) return <p className="p-8 text-muted">Loading…</p>
  if (!user) return <Navigate to="/login" replace state={{ next: here.pathname + here.search }} />
  return <Consent />
}

function Consent() {
  const { user, logout } = useAuth()
  const [query] = useSearchParams()
  const request = readRequest(query)
  const ask = useQuery({
    queryKey: ['connect', query.toString()], queryFn: () => apiPost<ConnectAsk>('/api/oauth/request', request), retry: false,
  })
  const workspaces = useQuery({ queryKey: ['workspaces'], queryFn: () => api<WorkspaceCard[]>('/api/crm/workspaces') })
  const [chosen, setChosen] = useState<string | null>(lastWorkspace)
  const [canWrite, setCanWrite] = useState(false)
  const answer = useMutation({
    mutationFn: (allow: boolean) => apiPost<{ redirectTo: string }>('/api/oauth/answer', {
      request, workspace: workspace?.slug ?? null, canWrite: canWrite && mayWrite, allow,
    }),
    onSuccess: r => window.location.assign(r.redirectTo),   // an address the gateway checked: Claude's own
  })
  const workspace = workspaces.data?.find(w => w.slug === chosen) ?? workspaces.data?.[0]
  const mayWrite = !!workspace && workspace.myRole !== 'Viewer'
  const a = ask.data

  if (ask.error) return (
    <Frame title="This request can't be used">
      <ErrorNote message={(ask.error as Error).message} />
      <p className="text-sm text-muted">Nothing was connected. If you didn't start this in Claude, close the page.</p>
    </Frame>
  )
  if (!a || workspaces.isLoading) return <Frame title="Connect Claude"><SkeletonRows rows={4} /></Frame>
  const busy = answer.isPending || answer.isSuccess
  return (
    <Frame title={`Connect ${a.clientName} to GrowthDesk?`}>
      <p className="text-sm">
        It will work as <span className="font-medium">{user!.name}</span> ({user!.email}).{' '}
        <button type="button" className="font-medium text-brand hover:underline" onClick={logout}>Not you?</button>
      </p>
      {workspaces.error && <ErrorNote message={(workspaces.error as Error).message} />}
      {workspaces.data?.length === 0 && <ErrorNote message="You aren't a member of any workspace yet." />}
      {workspace && (
        <>
          <label className="block text-sm font-medium">Workspace
            <select className={`${fieldClass} mt-1 font-normal`} value={workspace.slug} onChange={e => setChosen(e.target.value)}>
              {workspaces.data!.map(w => <option key={w.slug} value={w.slug}>{w.name} ({w.myRole})</option>)}
            </select>
          </label>
          <fieldset className="space-y-2">
            <legend className="mb-1 text-sm font-medium">{a.clientName} may</legend>
            <Choice checked={!canWrite || !mayWrite} onChange={() => setCanWrite(false)} title="Read only"
              text="Contacts, leads, notes and conversations, as far as you can see them." />
            <Choice checked={canWrite && mayWrite} disabled={!mayWrite} onChange={() => setCanWrite(true)} title="Read, and make changes"
              text={mayWrite ? 'Also add notes, write drafts that wait for approval, and move leads. Some stages start automatic messages; Claude is told to ask you first.' : 'Your role in this workspace is read-only.'} />
          </fieldset>
        </>
      )}
      <ul className="list-disc space-y-1 rounded-lg bg-sunken py-3 pl-8 pr-3 text-sm">
        <li>Names, contact details and messages that it reads go to Claude.</li>
        <li>It can't send a message itself: a person approves every draft here.</li>
        <li>The connection ends after 90 days, or when you disconnect it on the Agents page.</li>
      </ul>
      {a.local && (
        <p role="note" className="rounded-lg bg-warn-soft p-3 text-sm text-warn">
          The answer goes to a program on this computer ({a.answerGoesTo}). Allow it only if you just started this in Claude Code yourself.
        </p>
      )}
      {answer.error && <ErrorNote message={(answer.error as Error).message} />}
      <div className="flex flex-wrap gap-2">
        <Button disabled={!workspace || busy} onClick={() => answer.mutate(true)}>{busy ? 'One moment…' : 'Allow'}</Button>
        <Button variant="quiet" disabled={busy} onClick={() => answer.mutate(false)}>Don't allow</Button>
      </div>
      <p className="text-label text-muted">Afterwards you go back to {a.answerGoesTo}.</p>
    </Frame>
  )
}

function Frame({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main className="grid min-h-dvh place-items-center p-4">
      <div className="w-full max-w-md space-y-4 rounded-card border border-line bg-surface p-6 shadow-sm">
        <p className="text-sm font-semibold tracking-tight">Growth<span className="text-brand">Desk</span></p>
        <h1 className="text-xl font-semibold">{title}</h1>
        {children}
      </div>
    </main>
  )
}

function Choice({ title, text, ...input }: { title: string; text: string; checked: boolean; disabled?: boolean; onChange: () => void }) {
  return (
    <label className={`flex items-start gap-3 rounded-lg border p-3 text-sm ${input.checked ? 'border-brand' : 'border-line'} ${input.disabled ? 'opacity-60' : ''}`}>
      <input type="radio" name="access" className="mt-0.5 size-4 accent-brand" {...input} />
      <span><span className="font-medium">{title}</span><span className="block text-muted">{text}</span></span>
    </label>
  )
}
