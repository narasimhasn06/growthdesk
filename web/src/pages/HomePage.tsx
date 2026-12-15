import { useQuery } from '@tanstack/react-query'
import { useNavigate } from 'react-router'
import { api } from '../lib/api'
import { useAuth } from '../lib/session'
import { useWorkspace } from '../lib/workspaceContext'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'
import { Dashboard } from '../components/Dashboard'

type Ping = { service: string; user: string; roles: string[] }

const roleHint: Record<string, string> = {
  Manager: 'You see every lead and can change pipelines and members.',
  Seat: 'You see the leads assigned to you and their contacts.',
  Viewer: 'Read-only.',
}

export default function HomePage() {
  const { user } = useAuth()
  const { workspaces, loading, error, slug, select, info } = useWorkspace()
  const navigate = useNavigate()
  const ping = useQuery({ queryKey: ['crm-ping'], queryFn: () => api<Ping>('/api/crm/ping') })
  const open = (s: string, to: string) => { select(s); navigate(to) }

  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title={`Welcome, ${user?.name ?? ''}`} subtitle="One growth hub for three businesses" />
      {error && <ErrorNote message={error.message} />}
      {loading && !workspaces && <SkeletonRows rows={3} />}
      {workspaces?.length === 0 && <EmptyState title="No workspaces yet" hint="Ask a workspace manager to add you as a member." />}
      <div className="grid gap-4 md:grid-cols-3">
        {workspaces?.map(w => (
          <Card key={w.slug} title={w.name} className={w.slug === slug ? 'ring-2 ring-brand' : ''}>
            <p className="text-sm">{w.industry}</p>
            <div className="mt-3 flex flex-wrap gap-2">
              <Chip tone="info">{w.myRole}</Chip>
              <Chip>{w.openLeads} open leads</Chip>
              <Chip>{w.contacts} contacts</Chip>
            </div>
            <p className="mt-2 text-label text-muted">{roleHint[w.myRole]}</p>
            <div className="mt-4 flex flex-wrap gap-2">
              <Button onClick={() => open(w.slug, '/pipeline')}>Open pipeline</Button>
              <Button variant="quiet" onClick={() => open(w.slug, '/contacts')}>Contacts</Button>
            </div>
          </Card>
        ))}
      </div>
      {info && <Dashboard key={info.slug} info={info} />}
      <Card title="Service check">
        {ping.isLoading && <SkeletonRows rows={1} />}
        {ping.error && <ErrorNote message={(ping.error as Error).message} />}
        {ping.data && (
          <p className="flex flex-wrap items-center gap-2 text-sm">
            <Chip tone="ok">CRM service answered</Chip>
            <span className="text-muted">signed in as {ping.data.user} · {ping.data.roles.join(', ')}</span>
          </p>
        )}
      </Card>
    </section>
  )
}
