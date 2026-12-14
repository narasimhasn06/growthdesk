import { Navigate, NavLink, Outlet } from 'react-router'
import { useAuth } from '../lib/session'
import { useTheme, type Theme } from '../lib/theme'
import ReportProblem from './ReportProblem'

export default function AppLayout() {
  const { user, ready, logout } = useAuth()
  const { theme, setTheme } = useTheme()
  if (!ready) return <p className="p-8 text-muted">Loading…</p>
  if (!user) return <Navigate to="/login" replace />

  const nav = [
    { to: '/', label: 'Home' },
    { to: '/settings', label: 'Settings' },
  ]
  const side = ({ isActive }: { isActive: boolean }) =>
    `rounded-lg px-3 py-2 text-sm font-medium ${isActive ? 'bg-brand text-on-brand' : 'text-muted hover:bg-sunken hover:text-ink'}`
  const bottom = ({ isActive }: { isActive: boolean }) =>
    `py-3 text-center text-xs ${isActive ? 'font-semibold text-brand' : 'text-muted'}`

  return (
    <div className="min-h-dvh md:grid md:grid-cols-[14rem_1fr]">
      <aside className="hidden border-r border-line p-4 md:flex md:flex-col md:gap-1">
        <p className="mb-4 px-3 text-lg font-semibold tracking-tight">Growth<span className="text-brand">Desk</span></p>
        {nav.map(n => <NavLink key={n.to} to={n.to} end={n.to === '/'} className={side}>{n.label}</NavLink>)}
      </aside>
      <div className="flex min-h-dvh min-w-0 flex-col pb-14 md:pb-0">
        <header className="flex items-center justify-between gap-3 border-b border-line px-4 py-3">
          <span className="rounded-full bg-warn-soft px-3 py-1 text-label font-medium text-warn">Fake demo data only</span>
          <div className="flex items-center gap-2">
            <select aria-label="Theme" value={theme} onChange={e => setTheme(e.target.value as Theme)}
              className="rounded-lg border border-line bg-surface px-2 py-1 text-sm">
              <option value="system">System</option>
              <option value="light">Light</option>
              <option value="dark">Dark</option>
            </select>
            <span className="hidden text-sm text-muted sm:inline">{user.name} · {user.roles.join(', ')}</span>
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