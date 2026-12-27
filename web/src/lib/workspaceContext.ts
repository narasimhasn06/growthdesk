import { createContext, useContext } from 'react'
import type { WorkspaceCard, WorkspaceInfo } from './crm'

export type WorkspaceState = {
  workspaces: WorkspaceCard[] | undefined
  loading: boolean
  error: Error | null
  slug: string | null
  info: WorkspaceInfo | undefined
  select: (slug: string) => void
}

export const WORKSPACE_KEY = 'gd.workspace'
/** The workspace this browser showed last. */
export const lastWorkspace = () => { try { return localStorage.getItem(WORKSPACE_KEY) } catch { return null } }

export const WorkspaceContext = createContext<WorkspaceState | null>(null)

export function useWorkspace() {
  const ctx = useContext(WorkspaceContext)
  if (!ctx) throw new Error('useWorkspace must be used inside WorkspaceProvider')
  return ctx
}
