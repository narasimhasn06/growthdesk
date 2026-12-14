import type { ReactNode } from 'react'
import { useWorkspace } from '../lib/workspaceContext'
import type { WorkspaceInfo } from '../lib/crm'
import { EmptyState, ErrorNote, SkeletonRows } from './ui'

/** Renders its children only once a workspace is chosen and loaded. */
export function WorkspaceGate({ children }: { children: (info: WorkspaceInfo) => ReactNode }) {
  const { info, loading, error, workspaces } = useWorkspace()
  if (error) return <ErrorNote message={error.message} />
  if (loading) return <SkeletonRows rows={4} />
  if (workspaces && workspaces.length === 0)
    return <EmptyState title="No workspaces yet" hint="Ask a workspace manager to add you as a member." />
  if (!info) return <SkeletonRows rows={4} />
  return <>{children(info)}</>
}

export function Field({ label, children, hint }: { label: string; children: ReactNode; hint?: string }) {
  return (
    <label className="block text-sm">
      <span className="mb-1 block font-medium">{label}</span>
      {children}
      {hint && <span className="mt-1 block text-label text-muted">{hint}</span>}
    </label>
  )
}
