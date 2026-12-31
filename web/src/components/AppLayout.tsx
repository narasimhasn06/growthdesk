import { useEffect, useState } from 'react'
import { Navigate, NavLink, Outlet, useLocation } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import { ws } from '../lib/crm'
import type { AiStatus } from '../lib/ai'
import type { ConversationList } from '../lib/inbox'
import { badgeKey, type WarRoomBadge } from '../lib/warroom'
import { useAuth } from '../lib/session'
import { useTheme, type Theme } from '../lib/theme'
import { WorkspaceProvider } from '../lib/workspace'
import { useWorkspace } from '../lib/workspaceContext'
import ReportProblem from './ReportProblem'

const nav = [
  { to: '/', label: 'Home' },
  { to: '/assistant', label: 'Assistant' },
  { to: '/inbox', label: 'Inbox' },
  { to: '/bookings', label: 'Bookings' },
  { to: '/calls', label: 'Calls' },
  { to: '/ai', label: 'AI' },
  { to: '/agents', label: 'Agents' },
  { to: '/journeys', label: 'Journeys' },
  { to: '/content', label: 'Content' },
  { to: '/research', label: 'Research' },
  { to: '/commerce', label: 'Commerce' },
  { to: '/payments', label: 'Payments' },
  { to: '/automations', label: 'Automations' },
  { to: '/war-room', label: 'War room' },
  { to: '/client-packs', label: 'Client packs' },
  { to: '/pipeline', label: 'Pipeline' },
  { to: '/contacts', label: 'Contacts' },
  { to: '/intake', label: 'Intake' },
  { to: '/scoring', label: 'Scoring' },
  { to: '/workspace', label: 'Workspace' },
  { to: '/settings', label: 'Settings' },
]

/** Day 35: the four that fit on a phone's bottom bar; the others are behind More. */
const onBar = ['/', '/inbox', '/calls', '/pipeline']

export default function AppLayout() {
  const { user, ready } = useAuth()
  if (!ready) return <p className="p-8 text-muted">Loading…</p>
  if (!user) return <Navigate to="/login" replace />
  return (
    <WorkspaceProvider>
      <Shell />
    </WorkspaceProvider>
  )
}

function WorkspaceSwitcher() {
  const { workspaces, slug, select } = useWorkspace()
  if (!workspaces || workspaces.length === 0) return null
  return (
    <select aria-label="Workspace" value={slug ?? ''} onChange={e => select(e.target.value)}
      className="max-w-48 rounded-lg border border-line bg-surface px-2 py-1 text-sm font-medium">
      {workspaces.map(w => <option key={w.slug} value={w.slug}>{w.name}</option>)}
    </select>
  )
}

/** Unread conversations in the current workspace, for the Inbox badge. Shares the ['inbox'] key so replies refresh it. */
function useUnread(slug: string | null) {
  const q = useQuery({
    queryKey: ['inbox', slug, 'badge'],
    queryFn: () => api<ConversationList>(ws(slug!, '/inbox/conversations?take=1')),
    enabled: !!slug, refetchInterval: 30_000,
  })
  return q.data?.unread ?? 0
}

/** Day 8: AI drafts waiting for approval, for the AI badge. Shares the AI page's status query. */
function usePendingDrafts(slug: string | null) {
  const q = useQuery({
    queryKey: ['ai', slug, 'status'], queryFn: () => api<AiStatus>(ws(slug!, '/ai')), enabled: !!slug, refetchInterval: 30_000,
  })
  return q.data?.pending ?? 0
}

/** Day 36: open incidents, for the War room badge. */
function useOpenIncidents(slug: string | null) {
  const q = useQuery({
    queryKey: badgeKey(slug), queryFn: () => api<WarRoomBadge>(ws(slug!, '/war-room/badge')), enabled: !!slug, refetchInterval: 60_000,
  })
  return q.data?.open ?? 0
}

const Badge = ({ n, what = 'unread' }: { n: number; what?: string }) => n > 0
  ? <span className="ml-auto rounded-full bg-bad px-1.5 text-[11px] font-semibold leading-5 text-white" aria-label={`${n} ${what}`}>{n > 99 ? '99+' : n}</span>
  : null

function Shell() {
  const { user, logout } = useAuth()
  const { theme, setTheme } = useTheme()
  const { info, slug } = useWorkspace()
  const unread = useUnread(slug)
  const drafts = usePendingDrafts(slug)
  const incidents = useOpenIncidents(slug)
  const side = ({ isActive }: { isActive: boolean }) =>
    `flex items-center rounded-lg px-3 py-2 text-sm font-medium ${isActive ? 'bg-brand text-on-brand' : 'text-muted hover:bg-sunken hover:text-ink'}`

  return (
    <div className="min-h-dvh md:grid md:grid-cols-[14rem_1fr]">
      <aside className="no-print hidden border-r border-line p-4 md:flex md:flex-col md:gap-1">
        <p className="mb-4 px-3 text-lg font-semibold tracking-tight">Growth<span className="text-brand">Desk</span></p>
        {nav.map(n => <NavLink key={n.to} to={n.to} end={n.to === '/'} className={side}>{n.label}{n.to === '/inbox' && <Badge n={unread} />}{n.to === '/ai' && <Badge n={drafts} />}{n.to === '/war-room' && <Badge n={incidents} what="open" />}</NavLink>)}
      </aside>
      <div className="flex min-h-dvh min-w-0 flex-col pb-14 md:pb-0">
        <header className="no-print flex flex-wrap items-center justify-between gap-3 border-b border-line px-4 py-3">
          <div className="flex flex-wrap items-center gap-2">
            <WorkspaceSwitcher />
            {info && <span className="text-label text-muted">{info.myRole}</span>}
            <span className="hidden rounded-full bg-warn-soft px-3 py-1 text-label font-medium text-warn lg:inline">Fake demo data only</span>
          </div>
          <div className="flex items-center gap-2">
            <select aria-label="Theme" value={theme} onChange={e => setTheme(e.target.value as Theme)}
              className="rounded-lg border border-line bg-surface px-2 py-1 text-sm">
              <option value="system">System</option>
              <option value="light">Light</option>
              <option value="dark">Dark</option>
            </select>
            <span className="hidden text-sm text-muted sm:inline">{user!.name} · {user!.roles.join(', ')}</span>
            <ReportProblem />
            <button onClick={logout} className="rounded-lg px-2 py-1 text-sm hover:bg-sunken">Sign out</button>
          </div>
        </header>
        <main className="min-w-0 flex-1 p-4 md:p-6"><Outlet /></main>
      </div>
      <PhoneBar unread={unread} drafts={drafts} incidents={incidents} />
    </div>
  )
}

/** The menu on a phone: four pages and More, which opens the rest above the bar. */
function PhoneBar({ unread, drafts, incidents }: { unread: number; drafts: number; incidents: number }) {
  const { pathname } = useLocation()
  const [openAt, setOpenAt] = useState<string | null>(null)   // the page it was opened on, so going to another one closes it
  const open = openAt === pathname
  useEffect(() => {
    if (!open) return
    const close = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpenAt(null) }
    window.addEventListener('keydown', close)
    return () => window.removeEventListener('keydown', close)
  }, [open])
  const rest = nav.filter(n => !onBar.includes(n.to))
  const inRest = rest.some(n => pathname === n.to || pathname.startsWith(`${n.to}/`))
  const item = (active: boolean) => `flex h-11 min-w-0 items-center justify-center px-1 text-xs ${active ? 'font-semibold text-brand' : 'text-muted'}`
  return (
    <div className="no-print md:hidden">
      {open && (
        <>
          <button aria-label="Close the menu" className="fixed inset-0 z-20 bg-black/40" onClick={() => setOpenAt(null)} />
          <nav id="more-pages" aria-label="More pages" className="fixed inset-x-0 bottom-11 z-30 grid max-h-[70dvh] grid-cols-2 gap-1 overflow-y-auto rounded-t-card border-t border-line bg-surface p-3">
            {rest.map(n => (
              <NavLink key={n.to} to={n.to} onClick={() => setOpenAt(null)}
                className={({ isActive }) => `flex min-h-11 items-center rounded-lg px-3 text-sm font-medium ${isActive ? 'bg-brand text-on-brand' : 'hover:bg-sunken'}`}>
                {n.label}{n.to === '/ai' && <Badge n={drafts} />}{n.to === '/war-room' && <Badge n={incidents} what="open" />}
              </NavLink>
            ))}
          </nav>
        </>
      )}
      <nav aria-label="Main" className="fixed inset-x-0 bottom-0 z-30 grid h-11 grid-cols-5 border-t border-line bg-surface">
        {nav.filter(n => onBar.includes(n.to)).map(n => (
          <NavLink key={n.to} to={n.to} end={n.to === '/'} onClick={() => setOpenAt(null)} className={({ isActive }) => item(isActive && !open)}>
            {n.label}{n.to === '/inbox' && unread > 0 && <span className="ml-0.5 font-semibold text-bad" aria-label={`${unread} unread`}>•</span>}
          </NavLink>
        ))}
        <button aria-expanded={open} aria-controls="more-pages" onClick={() => setOpenAt(open ? null : pathname)} className={item(open || inRest)}>
          More{incidents > 0 ? <span className="ml-0.5 font-semibold text-bad" aria-label={`${incidents} open incidents`}>•</span> : drafts > 0 && <span className="ml-0.5 font-semibold text-info" aria-label={`${drafts} drafts waiting`}>•</span>}
        </button>
      </nav>
    </div>
  )
}
