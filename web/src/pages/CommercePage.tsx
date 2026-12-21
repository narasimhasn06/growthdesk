import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDateTime } from '../lib/format'
import {
  eventTone, levelLabel, levelTone, money, samples, words,
  type CommerceEventDetail, type CommerceEventRow, type CommerceOverview, type EventStatus, type OrderDetail, type OrderRow,
  type ProductRow, type SampleKind, type SampleSent, type SyncResult, type VariantRow,
} from '../lib/commerce'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Lots } from './LotsTab'
import { Reps, Wholesale } from './WholesaleTab'
import { Suggestions } from './DiscountsTab'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

export default function CommercePage() {
  return <WorkspaceGate>{info => <Commerce key={info.slug} info={info} />}</WorkspaceGate>
}

type Tab = 'orders' | 'products' | 'lots' | 'wholesale' | 'reps' | 'suggestions' | 'log'

/** Day 17: the workspace's Shopify store. Webhooks are checked, stored once and applied by a worker that retries;
 *  the webhook log shows every delivery and what happened to it. Day 18: the Admin API syncs the store and sets stock.
 *  Day 19: supplier lots, first expiry first, and the recall. Day 20: wholesale accounts, reps and commissions.
 *  Day 21: AI discount suggestions, approved into Shopify discount codes. */
function Commerce({ info }: { info: WorkspaceInfo }) {
  const [tab, setTab] = useState<Tab>('orders')
  const overview = useQuery({
    queryKey: ['commerce', info.slug, 'overview'],
    queryFn: () => api<CommerceOverview>(ws(info.slug, '/commerce')),
    refetchInterval: q => ((q.state.data?.pending ?? 0) > 0 ? 3_000 : 30_000),
  })
  const o = overview.data
  const waiting = (o?.failed ?? 0) + (o?.dead ?? 0)

  return (
    <section className="space-y-4">
      <PageHeader title="Commerce" subtitle={o?.shopDomain ? `Orders, products and webhooks from ${o.shopDomain}` : 'Connect a Shopify store'} />
      {overview.isLoading && <SkeletonRows rows={3} />}
      {overview.error && <ErrorNote message={(overview.error as Error).message} />}
      {o && (
        <>
          <div className="flex flex-wrap gap-2 text-sm">
            <Chip tone="info">{o.ordersLast30Days} orders in 30 days</Chip>
            {o.netLast30Days.length === 0 && <Chip tone="ok">{money(0, o.currency)} goods sold in 30 days</Chip>}
            {o.netLast30Days.map(n => (
              <Chip key={n.currency} tone={n.currency === o.currency ? 'ok' : 'neutral'}>
                {money(n.net, n.currency)} goods sold in 30 days{o.netLast30Days.length > 1 && ` (${n.orders} ${n.orders === 1 ? 'order' : 'orders'})`}
              </Chip>
            ))}
            <Chip>{o.products} products</Chip>
            {o.lowStock > 0 && <Chip tone="warn">{o.lowStock} low on stock</Chip>}
            <Chip>{o.customers} customers</Chip>
            {o.pending > 0 && <Chip tone="info">{o.pending} waiting</Chip>}
            {o.failed > 0 && <Chip tone="warn">{o.failed} to retry</Chip>}
            {o.dead > 0 && <Chip tone="bad">{o.dead} dead</Chip>}
          </div>
          <div className="grid gap-4 lg:grid-cols-2">
            <StoreCard o={o} info={info} />
            {info.canManage && o.shopDomain && <SamplesCard info={info} />}
          </div>
        </>
      )}

      <div role="tablist" aria-label="Commerce" className="flex gap-1 border-b border-line">
        {([['orders', 'Orders'], ['products', 'Products'], ['lots', 'Lots'], ['wholesale', 'Wholesale'], ['reps', 'Reps'], ['suggestions', 'Suggestions'], ['log', 'Webhook log']] as const).map(([key, label]) => (
          <button key={key} role="tab" aria-selected={tab === key} onClick={() => setTab(key)}
            className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${tab === key ? 'border-brand text-brand' : 'border-transparent text-muted hover:text-ink'}`}>
            {label}{key === 'log' && waiting > 0 && <span className="ml-1 font-semibold text-bad">({waiting})</span>}
          </button>
        ))}
      </div>
      {tab === 'orders' && <Orders info={info} hasStore={!!o?.shopDomain} />}
      {tab === 'products' && <Products info={info} currency={o?.currency ?? info.currency} canSetStock={!!o?.adminApi && !!o.syncedAt} />}
      {tab === 'lots' && <Lots info={info} canAddToStock={!!o?.adminApi && !!o.syncedAt} />}
      {tab === 'wholesale' && <Wholesale info={info} />}
      {tab === 'reps' && <Reps info={info} />}
      {tab === 'suggestions' && <Suggestions info={info} shopDomain={o?.shopDomain ?? null} adminApi={!!o?.adminApi} />}
      {tab === 'log' && <WebhookLog info={info} />}
    </section>
  )
}

function StoreCard({ o, info }: { o: CommerceOverview; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [domain, setDomain] = useState(o.shopDomain)
  const [copied, setCopied] = useState(false)
  const url = `${o.publicBaseUrl || window.location.origin}${o.hookPath}`
  const save = useMutation({
    mutationFn: () => apiSend<CommerceOverview>('PUT', ws(info.slug, '/commerce/store'), { shopDomain: domain }),
    onSuccess: data => { qc.setQueryData(['commerce', info.slug, 'overview'], data); setEditing(false) },
  })
  const error = save.error as ApiError | null
  const copy = async () => {
    await navigator.clipboard.writeText(url)
    setCopied(true)
    setTimeout(() => setCopied(false), 2000)
  }
  return (
    <Card title="Store">
      <div className="space-y-3 text-sm">
        <p className="flex flex-wrap items-center gap-2">
          {o.shopDomain ? <span className="font-medium">{o.shopDomain}</span> : <span className="text-muted">No store connected</span>}
          <Chip tone={o.secretSet ? 'ok' : 'warn'}>{o.secretSet ? 'Signing secret set' : 'No signing secret: webhooks refused'}</Chip>
          {info.canManage && !editing && <button className="font-medium text-brand hover:underline" onClick={() => setEditing(true)}>Change</button>}
        </p>
        {editing && (
          <div className="space-y-2">
            <Field label="Store address" hint="The myshopify.com address, not the shop's own domain">
              <input className={fieldClass} value={domain} maxLength={120} placeholder="northpaw-treats-demo.myshopify.com"
                onChange={e => setDomain(e.target.value)} />
            </Field>
            {error && <ErrorNote message={error.message} details={error.details} />}
            <span className="flex gap-2">
              <Button disabled={save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
              <Button variant="quiet" onClick={() => { setEditing(false); setDomain(o.shopDomain) }}>Cancel</Button>
            </span>
          </div>
        )}
        {o.shopDomain && <AdminApi o={o} info={info} />}
        <div>
          <p className="text-label text-muted">Webhook URL (Shopify admin › Settings › Notifications › Webhooks, JSON)</p>
          <p className="mt-1 flex flex-wrap items-center gap-2">
            <code className="break-all rounded bg-sunken px-2 py-1 text-label">{url}</code>
            <button className="text-label font-medium text-brand hover:underline" onClick={copy}>{copied ? 'Copied' : 'Copy'}</button>
          </p>
        </div>
        <p className="text-label text-muted">Events to add: {o.topics.join(', ')}</p>
        <p className="text-label text-muted">
          Each delivery is checked against the store's signature, stored once by its webhook id and answered at once; a worker
          applies it, retries failures after 1, 5 and 15 minutes, 1 and 4 hours, then marks it dead for a person to retry.
          {o.lastEventAt && <> Last delivery {formatDateTime(o.lastEventAt)}.</>}
        </p>
      </div>
    </Card>
  )
}

/** Day 18: the Admin API. Sync reads the store's name, currency, location and catalogue; the low-stock level is the
 *  workspace's own. */
function AdminApi({ o, info }: { o: CommerceOverview; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [lowAt, setLowAt] = useState(String(o.lowStockAt))
  const sync = useMutation({
    mutationFn: () => apiPost<SyncResult>(ws(info.slug, '/commerce/sync')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  const alert = useMutation({
    mutationFn: () => apiSend<{ lowStockAt: number }>('PUT', ws(info.slug, '/commerce/stock-alert'), { lowStockAt: Number(lowAt) }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  const syncError = sync.error as ApiError | null
  const alertError = alert.error as ApiError | null
  const r = sync.data
  return (
    <div className="space-y-2 rounded-lg border border-line p-3">
      <p className="flex flex-wrap items-center gap-2">
        <span className="font-medium">Admin API</span>
        <Chip tone={o.adminApi ? 'ok' : 'warn'}>{o.adminApi ? 'Connected' : 'Not set up: no sync or stock changes'}</Chip>
        {info.canManage && o.adminApi && (
          <Button variant="quiet" disabled={sync.isPending} onClick={() => sync.mutate()}>{sync.isPending ? 'Syncing…' : 'Sync now'}</Button>
        )}
      </p>
      {o.syncedAt ? (
        <p className="text-label text-muted">
          {o.shopName || o.shopDomain} · {o.shopCurrency || o.currency} · stock at {o.locationName || 'no location'}
          {o.locations > 1 && ` (1 of ${o.locations} locations)`} · synced {formatDateTime(o.syncedAt)}
        </p>
      ) : (
        o.adminApi && <p className="text-label text-muted">Not synced yet: Sync reads the store's currency, location and whole catalogue.</p>
      )}
      {r && (
        <p className="text-label" role="status">
          {r.added} products added, {r.updated} updated ({r.variants} variants, {r.pages} {r.pages === 1 ? 'page' : 'pages'})
          {r.capped && ' · stopped at 500 products'}.
        </p>
      )}
      {syncError && <ErrorNote message={syncError.message} details={syncError.details} />}
      <div className="flex flex-wrap items-end gap-2">
        <Field label="Low on stock at" hint="A variant with this many or fewer is flagged">
          <input className={`${fieldClass} w-24`} type="number" min={0} max={10000} value={lowAt} disabled={!info.canManage}
            onChange={e => setLowAt(e.target.value)} />
        </Field>
        {info.canManage && String(o.lowStockAt) !== lowAt && (
          <Button variant="quiet" disabled={alert.isPending} onClick={() => alert.mutate()}>{alert.isPending ? 'Saving…' : 'Save'}</Button>
        )}
      </div>
      {alertError && <ErrorNote message={alertError.message} details={alertError.details} />}
    </div>
  )
}

function SamplesCard({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const send = useMutation({
    mutationFn: (kind: SampleKind) => apiPost<SampleSent[]>(ws(info.slug, '/commerce/samples'), { kind }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['commerce', info.slug] })
      setTimeout(() => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }), 2500)   // after the worker's pass
    },
  })
  return (
    <Card title="Try the pipeline">
      <p className="mb-3 text-label text-muted">Sample deliveries shaped like Shopify's go through the same queue, duplicate check and worker.</p>
      <div className="grid gap-2 sm:grid-cols-2">
        {samples.map(s => (
          <button key={s.kind} disabled={send.isPending} onClick={() => send.mutate(s.kind)}
            className="rounded-lg border border-line p-2 text-left text-sm hover:bg-sunken disabled:opacity-50">
            <span className="block font-medium">{s.label}</span>
            <span className="block text-label text-muted">{s.shows}</span>
          </button>
        ))}
      </div>
      {send.error && <div className="mt-3"><ErrorNote message={(send.error as Error).message} /></div>}
      {send.data && (
        <ul className="mt-3 space-y-1 text-label" role="status">
          {send.data.map((s, i) => (
            <li key={i}><Chip tone={s.result.outcome === 'Queued' ? 'info' : s.result.outcome === 'Duplicate' ? 'warn' : 'neutral'}>{s.result.outcome}</Chip> {s.label}</li>
          ))}
        </ul>
      )}
    </Card>
  )
}

const th = 'px-2 py-2 text-left text-label font-medium text-muted'
const td = 'px-2 py-2 align-top'

function Orders({ info, hasStore }: { info: WorkspaceInfo; hasStore: boolean }) {
  const [open, setOpen] = useState<string | null>(null)
  const list = useQuery({ queryKey: ['commerce', info.slug, 'orders'], queryFn: () => api<OrderRow[]>(ws(info.slug, '/commerce/orders')) })
  if (list.isLoading) return <SkeletonRows rows={4} />
  if (list.error) return <ErrorNote message={(list.error as Error).message} />
  if (!list.data?.length) return <EmptyState title="No orders yet" hint={hasStore ? 'Orders arrive by webhook from the store, or try a sample order.' : 'Connect a Shopify store to receive its orders.'} />
  return (
    <div className="overflow-x-auto rounded-card border border-line bg-surface">
      <table className="w-full min-w-[40rem] text-sm">
        <thead><tr><th className={th}>Order</th><th className={th}>Customer</th><th className={th}>Items</th><th className={th}>Total</th><th className={th}>Status</th><th className={th}>Placed</th></tr></thead>
        <tbody>
          {list.data.map(o => (
            <OrderLine key={o.id} o={o} info={info} open={open === o.id} toggle={() => setOpen(x => (x === o.id ? null : o.id))} />
          ))}
        </tbody>
      </table>
    </div>
  )
}

function OrderLine({ o, info, open, toggle }: { o: OrderRow; info: WorkspaceInfo; open: boolean; toggle: () => void }) {
  const detail = useQuery({
    queryKey: ['commerce', info.slug, 'order', o.id], enabled: open,
    queryFn: () => api<OrderDetail>(ws(info.slug, `/commerce/orders/${o.id}`)),
  })
  return (
    <>
      <tr className="border-t border-line">
        <td className={td}>
          <button className="font-medium text-brand hover:underline" aria-expanded={open} onClick={toggle}>{o.name}</button>
          {o.test && <span className="ml-1 text-label text-muted">test</span>}
        </td>
        <td className={td}>
          {o.contactId ? <Link to={`/contacts/${o.contactId}`} className="text-brand hover:underline">{o.customer}</Link> : <span className="text-muted">{o.email ?? '—'}</span>}
        </td>
        <td className={td}>{o.items}</td>
        <td className={td}>
          {money(o.total, o.currency)}
          {Math.abs(o.goods - (o.total - o.refunded)) >= 0.005 && <span className="block text-label text-muted">{money(o.goods, o.currency)} goods</span>}
          {o.refunded > 0 && <span className="block text-label text-warn">{money(o.refunded, o.currency)} refunded</span>}
        </td>
        <td className={td}>
          <span className="flex flex-wrap gap-1">
            {o.cancelled ? <Chip tone="bad">Cancelled</Chip> : <Chip tone={o.financialStatus === 'paid' ? 'ok' : 'neutral'}>{words(o.financialStatus)}</Chip>}
            {o.fulfillmentStatus && <Chip>{words(o.fulfillmentStatus)}</Chip>}
            {o.discountCodes.map(c => <Chip key={c} tone="info">{c}</Chip>)}
          </span>
        </td>
        <td className={`${td} whitespace-nowrap text-muted`}>{formatDateTime(o.placedAt)}</td>
      </tr>
      {open && (
        <tr className="bg-sunken">
          <td colSpan={6} className="px-4 py-3">
            {detail.isLoading && <SkeletonRows rows={2} />}
            {detail.error && <ErrorNote message={(detail.error as Error).message} />}
            {detail.data && (
              <div className="space-y-1 text-sm">
                {detail.data.lines.map((l, i) => (
                  <p key={i} className={l.left === 0 ? 'text-muted' : ''}>
                    <span className={l.left === 0 ? 'line-through' : ''}>
                      {l.left} × {l.title} {l.sku && <span className="text-label text-muted">{l.sku}</span>} · {money(l.price, o.currency)}
                    </span>
                    {l.lots.map(t => (
                      <span key={t.code} className={`ml-2 text-label ${t.recalled ? 'font-medium text-bad' : 'text-muted'}`}>
                        lot {t.code}{l.lots.length > 1 && ` ×${t.quantity}`}{t.recalled && ' (recalled)'}
                      </span>
                    ))}
                    {l.left < l.quantity && (
                      <span className="ml-2 text-label text-warn">
                        {l.left === 0 ? `removed (${l.quantity} ordered)` : `${l.quantity - l.left} of ${l.quantity} removed`}
                      </span>
                    )}
                  </p>
                ))}
                <p className="text-label text-muted">
                  Subtotal {money(detail.data.subtotal, o.currency)} · discounts {money(detail.data.discounts, o.currency)} · Shopify id {o.externalId}
                </p>
              </div>
            )}
          </td>
        </tr>
      )}
    </>
  )
}

function Products({ info, currency, canSetStock }: { info: WorkspaceInfo; currency: string; canSetStock: boolean }) {
  const list = useQuery({ queryKey: ['commerce', info.slug, 'products'], queryFn: () => api<ProductRow[]>(ws(info.slug, '/commerce/products')) })
  if (list.isLoading) return <SkeletonRows rows={4} />
  if (list.error) return <ErrorNote message={(list.error as Error).message} />
  if (!list.data?.length) return <EmptyState title="No products yet" hint="Products arrive when they are created or edited in the store; Sync reads the whole catalogue, or try the sample catalogue." />
  return (
    <div className="grid gap-3 md:grid-cols-2">
      {list.data.map(p => (
        <Card key={p.id} className={p.deleted ? 'opacity-60' : ''}>
          <p className="flex flex-wrap items-center gap-2">
            <span className={`font-medium ${p.deleted ? 'line-through' : ''}`}>{p.title}</span>
            <Chip tone={p.deleted ? 'bad' : p.status === 'active' ? 'ok' : 'neutral'}>{p.deleted ? 'Deleted in store' : words(p.status)}</Chip>
            <Chip>{p.stock} in stock</Chip>
            {p.sample && <Chip>Sample</Chip>}
          </p>
          {(p.productType || p.tags.length > 0) && <p className="mt-1 text-label text-muted">{[p.productType, ...p.tags].filter(Boolean).join(' · ')}</p>}
          <ul className="mt-2 space-y-1 text-sm">
            {p.variants.map(v => (
              <VariantLine key={v.id} v={v} info={info} currency={currency}
                editable={info.canManage && canSetStock && !p.sample && !p.deleted && v.level !== 'Untracked'} />
            ))}
          </ul>
        </Card>
      ))}
    </div>
  )
}

/** Day 18: one variant's price and stock; a manager can set the stock in the store from here. Shopify changes it only if
 *  the store still has the level shown, so a sale made meanwhile is never overwritten. */
function VariantLine({ v, info, currency, editable }: { v: VariantRow; info: WorkspaceInfo; currency: string; editable: boolean }) {
  const qc = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [value, setValue] = useState(String(v.stock ?? 0))
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const save = useMutation({
    mutationFn: () => apiSend<VariantRow>('PUT', ws(info.slug, `/commerce/variants/${v.id}/stock`), { quantity: Number(value), requestId }),
    onSuccess: () => {
      setEditing(false)
      setRequestId(crypto.randomUUID())
      qc.invalidateQueries({ queryKey: ['commerce', info.slug] })
    },
  })
  const error = save.error as ApiError | null
  return (
    <li className="space-y-1">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span>{v.title} {v.sku && <span className="text-label text-muted">{v.sku}</span>}</span>
        <span className="flex items-center gap-2 whitespace-nowrap">
          {money(v.price, currency)}
          <Chip tone={levelTone(v.level)}>{levelLabel(v)}</Chip>
          {editable && !editing && (
            <button className="text-label font-medium text-brand hover:underline" onClick={() => { setValue(String(v.stock ?? 0)); setEditing(true) }}>
              Set
            </button>
          )}
        </span>
      </div>
      {editing && (
        <div className="flex flex-wrap items-center justify-end gap-2">
          <label className="sr-only" htmlFor={`stock-${v.id}`}>New stock for {v.title}</label>
          <input id={`stock-${v.id}`} className={`${fieldClass} w-24`} type="number" min={0} max={1000000} value={value}
            onChange={e => setValue(e.target.value)} />
          <Button disabled={save.isPending || value === '' || Number(value) === v.stock} onClick={() => save.mutate()}>
            {save.isPending ? 'Saving…' : 'Save to Shopify'}
          </Button>
          <Button variant="quiet" onClick={() => { setEditing(false); save.reset() }}>Cancel</Button>
        </div>
      )}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </li>
  )
}

const statuses: EventStatus[] = ['Pending', 'Done', 'Skipped', 'Failed', 'Dead']

function WebhookLog({ info }: { info: WorkspaceInfo }) {
  const [status, setStatus] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const list = useQuery({
    queryKey: ['commerce', info.slug, 'events', status],
    queryFn: () => api<CommerceEventRow[]>(ws(info.slug, `/commerce/events${status ? `?status=${status}` : ''}`)),
    refetchInterval: 5_000,
  })
  return (
    <div className="space-y-3">
      <label className="flex items-center gap-2 text-sm">
        <span className="text-muted">Show</span>
        <select className="rounded-lg border border-line bg-surface px-2 py-1" value={status} onChange={e => setStatus(e.target.value)}>
          <option value="">Every delivery</option>
          {statuses.map(s => <option key={s} value={s}>{s}</option>)}
        </select>
      </label>
      {list.isLoading && <SkeletonRows rows={4} />}
      {list.error && <ErrorNote message={(list.error as Error).message} />}
      {list.data?.length === 0 && <EmptyState title="No deliveries" hint="Deliveries from the store, and samples, show here as they arrive." />}
      {list.data && list.data.length > 0 && (
        <ul className="divide-y divide-line rounded-card border border-line bg-surface">
          {list.data.map(e => (
            <EventItem key={e.id} e={e} info={info} open={open === e.id} toggle={() => setOpen(x => (x === e.id ? null : e.id))} />
          ))}
        </ul>
      )}
    </div>
  )
}

function EventItem({ e, info, open, toggle }: { e: CommerceEventRow; info: WorkspaceInfo; open: boolean; toggle: () => void }) {
  const qc = useQueryClient()
  const detail = useQuery({
    queryKey: ['commerce', info.slug, 'event', e.id], enabled: open,
    queryFn: () => api<CommerceEventDetail>(ws(info.slug, `/commerce/events/${e.id}`)),
  })
  const retry = useMutation({
    mutationFn: () => apiPost<CommerceEventRow>(ws(info.slug, `/commerce/events/${e.id}/retry`)),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  return (
    <li className="space-y-1 p-3 text-sm">
      <p className="flex flex-wrap items-center gap-2">
        <Chip tone={eventTone(e.status)}>{e.status}</Chip>
        <span className="font-medium">{e.topic}</span>
        {e.resourceId && <span className="text-label text-muted">id {e.resourceId}</span>}
        {e.sample && <Chip>Sample</Chip>}
        {e.test && <Chip>Shopify test</Chip>}
        <span className="ml-auto text-label text-muted">{formatDateTime(e.receivedAt)}</span>
      </p>
      {e.note && <p className="text-muted">{e.note}</p>}
      <p className="flex flex-wrap items-center gap-3 text-label text-muted">
        <span>{e.attempts} {e.attempts === 1 ? 'attempt' : 'attempts'}</span>
        {e.nextAttemptAt && <span>next try {formatDateTime(e.nextAttemptAt)}</span>}
        <button className="font-medium text-brand hover:underline" aria-expanded={open} onClick={toggle}>{open ? 'Hide payload' : 'Payload'}</button>
        {info.canManage && (e.status === 'Failed' || e.status === 'Dead') && (
          <button className="font-medium text-brand hover:underline disabled:opacity-50" disabled={retry.isPending} onClick={() => retry.mutate()}>
            {retry.isPending ? 'Retrying…' : 'Retry now'}
          </button>
        )}
      </p>
      {retry.error && <ErrorNote message={(retry.error as Error).message} />}
      {open && detail.data && (
        <div className="space-y-1">
          <p className="text-label text-muted">Delivery {e.deliveryId} · store {detail.data.shop}{detail.data.eventId && ` · event ${detail.data.eventId}`}</p>
          <pre className="max-h-80 overflow-auto rounded-lg bg-sunken p-3 text-label">{detail.data.payload}</pre>
        </div>
      )}
      {open && detail.error && <ErrorNote message={(detail.error as Error).message} />}
    </li>
  )
}
