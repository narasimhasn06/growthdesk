import { useQuery } from '@tanstack/react-query'
import { api } from '../lib/api'
import { useAuth } from '../lib/session'
import { Card, Chip, ErrorNote, PageHeader, SkeletonRows } from '../components/ui'

type Ping = { service: string; user: string; roles: string[] }

// Day 1: fixed text. Day 3 loads the workspaces from the CRM service.
const workspaces = [
  { name: 'Harbourline Estates', industry: 'Property sales, lettings and mortgages', shows: 'Pipelines, journeys, unified inbox, voice agent' },
  { name: 'Northpaw Treats', industry: 'Pet-treat brand on Shopify', shows: 'Orders, discounts, lots and recall, payments' },
  { name: 'Falcon Sports Academy', industry: 'Sports training academy', shows: 'Arabic and English WhatsApp bot, registrations, renewals' },
]

export default function HomePage() {
  const { user } = useAuth()
  const ping = useQuery({ queryKey: ['crm-ping'], queryFn: () => api<Ping>('/api/crm/ping') })

  return (
    <section className="max-w-5xl space-y-5">
      <PageHeader title={`Welcome, ${user?.name ?? ''}`} subtitle="One growth hub for three businesses" />
      <div className="grid gap-4 md:grid-cols-3">
        {workspaces.map(w => (
          <Card key={w.name} title={w.name}>
            <p className="text-sm">{w.industry}</p>
            <p className="mt-2 text-sm text-muted">{w.shows}</p>
          </Card>
        ))}
      </div>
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
