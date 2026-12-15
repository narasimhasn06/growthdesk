import { Navigate, NavLink, Outlet } from 'react-router'
import { useAuth } from '../lib/session'
import { useTheme, type Theme } from '../lib/theme'
import { WorkspaceProvider } from '../lib/workspace'
import { useWorkspace } from '../lib/workspaceContext'
import ReportProblem from './ReportProblem'

const nav = [
  { to: '/', label: 'Home' },
  { to: '/pipeline', label: 'Pipeline' },
  { to: '/contacts', label: 'Contacts' },
  { to: '/intake', label: 'Intake' },
  { to: '/scoring', label: 'Scoring' },
  { to: '/workspace', label: 'Workspace' },
  { to: '/settings', label: 'Settings' },
]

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

function Shell() {
  const { user, logout } = useAuth()
  const { theme, setTheme } = useTheme()
  const { info } = useWorkspace()
  const side = ({ isActive }: { isActive: boolean }) =>
    `rounded-lg px-3 py-2 text-sm font-medium ${isActive ? 'bg-brand text-on-brand' : 'text-muted hover:bg-sunken hover:text-ink'}`
  const bottom = ({ isActive }: { isActive: boolean }) =>
    `truncate px-0.5 py-3 text-center text-[11px] leading-tight ${isActive ? 'font-semibold text-brand' : 'text-muted'}`

  return (
    <div className="min-h-dvh md:grid md:grid-cols-[14rem_1fr]">
      <aside className="hidden border-r border-line p-4 md:flex md:flex-col md:gap-1">
        <p className="mb-4 px-3 text-lg font-semibold tracking-tight">Growth<span className="text-brand">Desk</span></p>
        {nav.map(n => <NavLink key={n.to} to={n.to} end={n.to === '/'} className={side}>{n.label}</NavLink>)}
      </aside>
      <div className="flex min-h-dvh min-w-0 flex-col pb-14 md:pb-0">
        <header className="flex flex-wrap items-center justify-between gap-3 border-b border-line px-4 py-3">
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
      <nav className="fixed inset-x-0 bottom-0 grid border-t border-line bg-surface md:hidden"
        style={{ gridTemplateColumns: `repeat(${nav.length}, minmax(0, 1fr))` }}>
        {nav.map(n => <NavLink key={n.to} to={n.to} end={n.to === '/'} className={bottom}>{n.label}</NavLink>)}
      </nav>
    </div>
  )
}
