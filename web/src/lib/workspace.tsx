import { useMemo, useState, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from './api'
import { ws, type WorkspaceCard, type WorkspaceInfo } from './crm'
import { WorkspaceContext, type WorkspaceState } from './workspaceContext'

const KEY = 'gd.workspace'
const read = () => { try { return localStorage.getItem(KEY) } catch { return null } }
const write = (slug: string) => { try { localStorage.setItem(KEY, slug) } catch { /* private mode: keep it in memory */ } }

/** Which workspace (tenant) the user is working in. Remembered per browser; falls back to the first one. */
export function WorkspaceProvider({ children }: { children: ReactNode }) {
  const [chosen, setChosen] = useState<string | null>(read)
  const list = useQuery({ queryKey: ['workspaces'], queryFn: () => api<WorkspaceCard[]>('/api/crm/workspaces') })
  const slug = list.data?.some(w => w.slug === chosen) ? chosen : (list.data?.[0]?.slug ?? null)
  const info = useQuery({
    queryKey: ['ws', slug],
    queryFn: () => api<WorkspaceInfo>(ws(slug!)),
    enabled: !!slug,
  })

  const value = useMemo<WorkspaceState>(() => ({
    workspaces: list.data,
    loading: list.isLoading || (!!slug && info.isLoading),
    error: (list.error ?? info.error) as Error | null,
    slug,
    info: info.data,
    select: (s: string) => { write(s); setChosen(s) },
  }), [list.data, list.isLoading, list.error, slug, info.data, info.isLoading, info.error])

  return <WorkspaceContext.Provider value={value}>{children}</WorkspaceContext.Provider>
}
