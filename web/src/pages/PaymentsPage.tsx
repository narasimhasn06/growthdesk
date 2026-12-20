import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import {
  accessWords, deliveryTone, grantTone, paymentLabel, paymentSamples, paymentTone, providerTone,
  type GrantRow, type OfferRow, type PaymentRow, type PaymentSampleKind, type PaymentSampleResult, type PaymentsOverview,
} from '../lib/payments'
import { Field, WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, PageHeader, SkeletonRows, fieldClass } from '../components/ui'

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'

export default function PaymentsPage() {
  return <WorkspaceGate>{info => <Payments key={info.slug} info={info} />}</WorkspaceGate>
}

type Tab = 'payments' | 'access' | 'offers' | 'log'

/** Day 22: payments and access. A manager sends a Razorpay payment link for an offer; Razorpay's signed webhooks come back
 *  through the same queue as Shopify's (stored once by event id, retried, dead-lettered), and a payment grants access,
 *  a full refund revokes it, and a failed attempt grants nothing. The access provider (Kajabi, Skool, Whop or a Zapier
 *  webhook) is told each change. */
function Payments({ info }: { info: WorkspaceInfo }) {
  const [tab, setTab] = useState<Tab>('payments')
  const key = ['payments', info.slug]
  const overview = useQuery({
    queryKey: key,
    queryFn: () => api<PaymentsOverview>(ws(info.slug, '/payments')),
    refetchInterval: q => (q.state.data?.payments.some(p => p.status === 'LinkSent') ? 5_000 : 30_000),
  })
  const o = overview.data
  const waiting = o?.deliveries.filter(d => d.status === 'Failed' || d.status === 'Dead').length ?? 0

  return (
    <section className="space-y-4">
      <PageHeader title="Payments" subtitle="Razorpay payment links, and the access a payment gives" />
      {overview.isLoading && <SkeletonRows rows={3} />}
      {overview.error && <ErrorNote message={(overview.error as Error).message} />}
      {o && (
        <>
          <div className="flex flex-wrap gap-2 text-sm">
            <Chip tone="info">{o.paidCount} paid</Chip>
            <Chip tone="ok">{o.revenue} after refunds</Chip>
            <Chip>{o.members} {o.members === 1 ? 'member' : 'members'} with access</Chip>
            {waiting > 0 && <Chip tone="warn">{waiting} deliveries to look at</Chip>}
          </div>
          <div className="grid gap-4 lg:grid-cols-2">
            <SetupCard o={o} />
            {info.canManage && <SamplesCard info={info} />}
          </div>
        </>
      )}

      <div role="tablist" aria-label="Payments" className="flex gap-1 border-b border-line">
        {([['payments', 'Payments'], ['access', 'Access'], ['offers', 'Offers'], ['log', 'Webhook log']] as const).map(([k, label]) => (
          <button key={k} role="tab" aria-selected={tab === k} onClick={() => setTab(k)}
            className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${tab === k ? 'border-brand text-brand' : 'border-transparent text-muted hover:text-ink'}`}>
            {label}{k === 'log' && waiting > 0 && <span className="ml-1 font-semibold text-bad">({waiting})</span>}
          </button>
        ))}
      </div>
      {o && tab === 'payments' && <PaymentsTab info={info} o={o} />}
      {o && tab === 'access' && <AccessTab info={info} grants={o.grants} />}
      {o && tab === 'offers' && <OffersTab info={info} offers={o.offers} />}
      {o && tab === 'log' && <LogTab info={info} o={o} />}
    </section>
  )
}

function CopyText({ text }: { text: string }) {
  const [copied, setCopied] = useState(false)
  const copy = async () => {
    await navigator.clipboard.writeText(text)
    setCopied(true)
    setTimeout(() => setCopied(false), 2000)
  }
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <code className="break-all rounded bg-sunken px-2 py-1 text-label">{text}</code>
      <button className="text-label font-medium text-brand hover:underline" onClick={copy}>{copied ? 'Copied' : 'Copy'}</button>
    </span>
  )
}

function SetupCard({ o }: { o: PaymentsOverview }) {
  const url = `${o.publicBaseUrl || window.location.origin}${o.hookPath}`
  return (
    <Card title="Razorpay">
      <div className="space-y-3 text-sm">
        <p className="flex flex-wrap gap-2">
          <Chip tone={o.keysSet ? 'ok' : 'warn'}>{o.keysSet ? 'API keys set' : 'No API keys: links can’t be sent'}</Chip>
          {o.keysSet && <Chip tone={o.testKeys ? 'info' : 'warn'}>{o.testKeys ? 'Test mode' : 'Not test keys'}</Chip>}
          <Chip tone={o.webhookSecretSet ? 'ok' : 'warn'}>{o.webhookSecretSet ? 'Webhook secret set' : 'No webhook secret: webhooks refused'}</Chip>
        </p>
        <div>
          <p className="text-label text-muted">Webhook URL (Razorpay Dashboard › Accounts &amp; Settings › Webhooks)</p>
          <p className="mt-1"><CopyText text={url} /></p>
        </div>
        <p className="text-label text-muted">Events to tick: {o.events.join(', ')}</p>
        <p className="text-label text-muted">Access provider: <span className="font-medium text-ink">{o.provider}</span></p>
        <p className="text-label text-muted">
          Each delivery is checked against the webhook secret, stored once by its x-razorpay-event-id and answered at once; the
          commerce worker applies it and retries failures. A payment has at most one access grant, so nothing is applied twice.
        </p>
      </div>
    </Card>
  )
}

function SamplesCard({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const send = useMutation({
    mutationFn: (kind: PaymentSampleKind) => apiPost<PaymentSampleResult>(ws(info.slug, '/payments/samples'), { kind }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['payments', info.slug] }),
  })
  const r = send.data
  return (
    <Card title="Try it with samples">
      <p className="text-label text-muted">Razorpay-shaped deliveries through the same queue and handler. Nothing reaches Razorpay.</p>
      <div className="mt-3 grid gap-2 sm:grid-cols-2">
        {paymentSamples.map(s => (
          <button key={s.kind} disabled={send.isPending} onClick={() => send.mutate(s.kind)}
            className="rounded-lg border border-line px-3 py-2 text-left hover:border-brand disabled:opacity-50">
            <span className="block text-sm font-medium">{s.title}</span>
            <span className="block text-label text-muted">{s.hint}</span>
          </button>
        ))}
      </div>
      {r && (
        <div className="mt-3 text-label" role="status">
          <p className="font-medium">{r.payment.name} · {r.payment.offerName}: {paymentLabel(r.payment.status)}</p>
          <ul className="mt-1 list-disc pl-5 text-muted">{r.steps.map(s => <li key={s}>{s}</li>)}</ul>
        </div>
      )}
      {send.error && <ErrorNote message={(send.error as ApiError).message} details={(send.error as ApiError).details} />}
    </Card>
  )
}

// ---- payments ----

function PaymentsTab({ info, o }: { info: WorkspaceInfo; o: PaymentsOverview }) {
  return (
    <div className="space-y-4">
      {info.canManage && <SendLink info={info} o={o} />}
      {o.payments.length === 0
        ? <EmptyState title="No payments yet" hint="Send a payment link, or try the samples." />
        : (
          <Card>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead className="text-label text-muted"><tr>
                  <th className={th}>Customer</th><th className={th}>Offer</th><th className={th}>Amount</th><th className={th}>Status</th>
                  <th className={th}>Link</th><th className={th}>Sent</th>
                </tr></thead>
                <tbody>
                  {o.payments.map(p => <PaymentLine key={p.id} p={p} />)}
                </tbody>
              </table>
            </div>
          </Card>
        )}
    </div>
  )
}

function PaymentLine({ p }: { p: PaymentRow }) {
  return (
    <tr className="border-t border-line">
      <td className={td}>
        <span className="font-medium">{p.name}</span>{p.sample && <span className="ml-1 text-label text-muted">sample</span>}
        <span className="block text-label text-muted">{p.email ?? p.phone}</span>
      </td>
      <td className={td}>{p.offerName}</td>
      <td className={td}>
        {p.amount}
        {p.refunded && <span className="block text-label text-warn">{p.refunded} refunded</span>}
      </td>
      <td className={td}>
        <Chip tone={paymentTone(p.status)}>{paymentLabel(p.status)}</Chip>
        {p.paidAt && <span className="block text-label text-muted">{formatDateTime(p.paidAt)}{p.method && ` · ${p.method}`}</span>}
        {p.lastError && <span className="block text-label text-warn">{p.lastError}</span>}
        {p.failedAttempts > 0 && p.status === 'Paid' && <span className="block text-label text-muted">after {p.failedAttempts} failed {p.failedAttempts === 1 ? 'try' : 'tries'}</span>}
      </td>
      <td className={td}>
        {p.linkUrl
          ? <a className="text-label font-medium text-brand hover:underline" href={p.linkUrl} target="_blank" rel="noreferrer">{p.linkUrl.replace('https://', '')}</a>
          : <span className="text-label text-muted">{p.linkId}</span>}
        {p.paymentId && <span className="block text-label text-muted">{p.paymentId}</span>}
      </td>
      <td className={td}><span className="text-label text-muted">{formatDateTime(p.createdAt)}<br />{p.createdBy}</span></td>
    </tr>
  )
}

function SendLink({ info, o }: { info: WorkspaceInfo; o: PaymentsOverview }) {
  const qc = useQueryClient()
  const active = o.offers.filter(x => x.active)
  const [offerId, setOfferId] = useState('')
  const [name, setName] = useState('')
  const [email, setEmail] = useState('')
  const [phone, setPhone] = useState('')
  const send = useMutation({
    mutationFn: () => apiPost<PaymentRow>(ws(info.slug, '/payments/links'),
      { offerId: offerId || active[0]?.id || null, name, email: email || null, phone: phone || null }),
    onSuccess: () => { qc.invalidateQueries({ queryKey: ['payments', info.slug] }); setName(''); setEmail(''); setPhone('') },
  })
  const error = send.error as ApiError | null
  return (
    <Card title="Send a payment link">
      {active.length === 0
        ? <p className="text-sm text-muted">Add an offer first (Offers tab), or try the samples: they add two demo offers.</p>
        : (
          <form className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4" onSubmit={e => { e.preventDefault(); send.mutate() }}>
            <Field label="Offer">
              <select className={fieldClass} value={offerId || active[0].id} onChange={e => setOfferId(e.target.value)}>
                {active.map(x => <option key={x.id} value={x.id}>{x.name} · {x.amount}</option>)}
              </select>
            </Field>
            <Field label="Name"><input className={fieldClass} value={name} onChange={e => setName(e.target.value)} /></Field>
            <Field label="Email"><input className={fieldClass} type="email" value={email} onChange={e => setEmail(e.target.value)} /></Field>
            <Field label="Phone (optional)" hint="Indian numbers: +91…">
              <input className={fieldClass} value={phone} onChange={e => setPhone(e.target.value)} />
            </Field>
            <div className="sm:col-span-2 lg:col-span-4 flex flex-wrap items-center gap-3">
              <Button disabled={send.isPending || !o.keysSet}>{send.isPending ? 'Creating…' : 'Create payment link'}</Button>
              {!o.keysSet && <span className="text-label text-muted">Add the Razorpay test keys first (see the Razorpay card).</span>}
            </div>
          </form>
        )}
      {send.data?.linkUrl && (
        <div className="mt-3 text-sm" role="status">
          <p className="font-medium">Link for {send.data.name}: {send.data.amount}, open for 7 days</p>
          <p className="mt-1"><CopyText text={send.data.linkUrl} /></p>
        </div>
      )}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </Card>
  )
}

// ---- access ----

function AccessTab({ info, grants }: { info: WorkspaceInfo; grants: GrantRow[] }) {
  if (grants.length === 0) return <EmptyState title="Nobody has access yet" hint="A paid link grants it." />
  return (
    <Card>
      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <thead className="text-label text-muted"><tr>
            <th className={th}>Member</th><th className={th}>Offer</th><th className={th}>Access</th><th className={th}>Provider</th>
            {info.canManage && <th className={th}></th>}
          </tr></thead>
          <tbody>{grants.map(g => <GrantLine key={g.id} info={info} g={g} />)}</tbody>
        </table>
      </div>
    </Card>
  )
}

function GrantLine({ info, g }: { info: WorkspaceInfo; g: GrantRow }) {
  const qc = useQueryClient()
  const [asking, setAsking] = useState(false)
  const [reason, setReason] = useState('')
  const done = () => qc.invalidateQueries({ queryKey: ['payments', info.slug] })
  const revoke = useMutation({
    mutationFn: () => apiPost<GrantRow>(ws(info.slug, `/payments/grants/${g.id}/revoke`), { reason: reason || null }),
    onSuccess: () => { setAsking(false); done() },
  })
  const sync = useMutation({ mutationFn: () => apiPost<GrantRow>(ws(info.slug, `/payments/grants/${g.id}/sync`)), onSuccess: done })
  const error = (revoke.error ?? sync.error) as ApiError | null
  return (
    <tr className="border-t border-line">
      <td className={td}>
        <span className="font-medium">{g.name}</span>{g.sample && <span className="ml-1 text-label text-muted">sample</span>}
        <span className="block text-label text-muted">{g.email}</span>
      </td>
      <td className={td}>{g.offerName}</td>
      <td className={td}>
        <Chip tone={grantTone(g.state)}>{g.state}</Chip>
        <span className="block text-label text-muted">
          from {formatDate(g.grantedAt)}{g.endsAt ? ` to ${formatDate(g.endsAt)}` : ', no end'}
        </span>
        {g.revokedAt && <span className="block text-label text-muted">{g.revokedReason} · {g.revokedBy}, {formatDateTime(g.revokedAt)}</span>}
      </td>
      <td className={td}>
        <Chip tone={providerTone(g.providerState)}>{g.providerState === 'Off' ? 'GrowthDesk only' : g.providerState}</Chip>
        <span className="block text-label text-muted">{g.providerNote}</span>
      </td>
      {info.canManage && (
        <td className={td}>
          <div className="flex flex-wrap gap-2">
            {g.providerState === 'Failed' && (
              <Button variant="quiet" disabled={sync.isPending} onClick={() => sync.mutate()}>{sync.isPending ? 'Syncing…' : 'Retry sync'}</Button>
            )}
            {g.state !== 'Revoked' && !asking && <Button variant="quiet" onClick={() => setAsking(true)}>Revoke</Button>}
          </div>
          {asking && (
            <form className="mt-2 flex flex-wrap gap-2" onSubmit={e => { e.preventDefault(); revoke.mutate() }}>
              <input className={fieldClass} placeholder="Why (optional)" value={reason} onChange={e => setReason(e.target.value)} />
              <Button disabled={revoke.isPending}>{revoke.isPending ? 'Revoking…' : 'Revoke access'}</Button>
              <Button type="button" variant="quiet" onClick={() => setAsking(false)}>Cancel</Button>
            </form>
          )}
          {error && <ErrorNote message={error.message} />}
        </td>
      )}
    </tr>
  )
}

// ---- offers ----

function OffersTab({ info, offers }: { info: WorkspaceInfo; offers: OfferRow[] }) {
  const [editing, setEditing] = useState<OfferRow | 'new' | null>(null)
  return (
    <div className="space-y-4">
      {info.canManage && editing === null && <Button onClick={() => setEditing('new')}>New offer</Button>}
      {editing !== null && <OfferForm info={info} offer={editing === 'new' ? null : editing} onDone={() => setEditing(null)} />}
      {offers.length === 0
        ? <EmptyState title="No offers yet" hint="An offer is what a payment gives access to: a course, a club, a members' area." />
        : (
          <Card>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead className="text-label text-muted"><tr>
                  <th className={th}>Offer</th><th className={th}>Price</th><th className={th}>Access</th><th className={th}>Paid</th>
                  <th className={th}>Members</th><th className={th}>After refunds</th>{info.canManage && <th className={th}></th>}
                </tr></thead>
                <tbody>
                  {offers.map(x => <OfferLine key={x.id} info={info} x={x} onEdit={() => setEditing(x)} />)}
                </tbody>
              </table>
            </div>
          </Card>
        )}
    </div>
  )
}

function OfferLine({ info, x, onEdit }: { info: WorkspaceInfo; x: OfferRow; onEdit: () => void }) {
  const qc = useQueryClient()
  const toggle = useMutation({
    mutationFn: () => apiSend<OfferRow>('PUT', ws(info.slug, `/payments/offers/${x.id}`), { active: !x.active }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['payments', info.slug] }),
  })
  return (
    <tr className="border-t border-line">
      <td className={td}>
        <span className="font-medium">{x.name}</span>{!x.active && <span className="ml-2"><Chip>Paused</Chip></span>}
        {x.description && <span className="block text-label text-muted">{x.description}</span>}
      </td>
      <td className={td}>{x.amount}</td>
      <td className={td}>{accessWords(x.accessDays)}</td>
      <td className={td}>{x.paid}</td>
      <td className={td}>{x.members}</td>
      <td className={td}>{x.revenue}</td>
      {info.canManage && (
        <td className={td}>
          <div className="flex gap-2">
            <Button variant="quiet" onClick={onEdit}>Edit</Button>
            <Button variant="quiet" disabled={toggle.isPending} onClick={() => toggle.mutate()}>{x.active ? 'Pause' : 'Resume'}</Button>
          </div>
        </td>
      )}
    </tr>
  )
}

function OfferForm({ info, offer, onDone }: { info: WorkspaceInfo; offer: OfferRow | null; onDone: () => void }) {
  const qc = useQueryClient()
  const [name, setName] = useState(offer?.name ?? '')
  const [description, setDescription] = useState(offer?.description ?? '')
  const [amount, setAmount] = useState(offer ? String(offer.amountMinor / 100) : '')
  const [days, setDays] = useState(offer?.accessDays ? String(offer.accessDays) : '')
  const save = useMutation({
    mutationFn: () => {
      const body = { name, description: description || null, amount: Number(amount), accessDays: days ? Number(days) : null, active: offer?.active ?? true }
      return offer ? apiSend<OfferRow>('PUT', ws(info.slug, `/payments/offers/${offer.id}`), body) : apiPost<OfferRow>(ws(info.slug, '/payments/offers'), body)
    },
    onSuccess: () => { qc.invalidateQueries({ queryKey: ['payments', info.slug] }); onDone() },
  })
  const error = save.error as ApiError | null
  return (
    <Card title={offer ? `Edit ${offer.name}` : 'New offer'}>
      <form className="grid gap-3 sm:grid-cols-2" onSubmit={e => { e.preventDefault(); save.mutate() }}>
        <Field label="Name"><input className={fieldClass} value={name} onChange={e => setName(e.target.value)} /></Field>
        <Field label="Price (₹)" hint="₹1 to ₹50,000">
          <input className={fieldClass} inputMode="decimal" value={amount} onChange={e => setAmount(e.target.value)} />
        </Field>
        <Field label="Access days" hint="Empty: until revoked">
          <input className={fieldClass} inputMode="numeric" value={days} onChange={e => setDays(e.target.value)} />
        </Field>
        <Field label="Description (optional)">
          <input className={fieldClass} value={description} onChange={e => setDescription(e.target.value)} />
        </Field>
        <div className="flex gap-2 sm:col-span-2">
          <Button disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          <Button type="button" variant="quiet" onClick={onDone}>Cancel</Button>
        </div>
      </form>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </Card>
  )
}

// ---- the webhook log ----

function LogTab({ info, o }: { info: WorkspaceInfo; o: PaymentsOverview }) {
  const qc = useQueryClient()
  const retry = useMutation({
    mutationFn: (id: string) => apiPost(ws(info.slug, `/commerce/events/${id}/retry`)),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['payments', info.slug] }),
  })
  if (o.deliveries.length === 0) return <EmptyState title="No Razorpay deliveries yet" hint="They appear here as Razorpay sends them, samples included." />
  return (
    <Card>
      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <thead className="text-label text-muted"><tr>
            <th className={th}>Received</th><th className={th}>Event</th><th className={th}>Status</th><th className={th}>What happened</th>
            {info.canManage && <th className={th}></th>}
          </tr></thead>
          <tbody>
            {o.deliveries.map(d => (
              <tr key={d.id} className="border-t border-line">
                <td className={td}><span className="text-label">{formatDateTime(d.receivedAt)}</span></td>
                <td className={td}>
                  {d.topic}{d.sample && <span className="ml-1 text-label text-muted">sample</span>}
                  <span className="block text-label text-muted">{d.deliveryId}</span>
                </td>
                <td className={td}>
                  <Chip tone={deliveryTone(d.status)}>{d.status}</Chip>
                  {d.attempts > 1 && <span className="block text-label text-muted">{d.attempts} tries</span>}
                </td>
                <td className={td}><span className="text-label">{d.note}</span></td>
                {info.canManage && (
                  <td className={td}>
                    {(d.status === 'Failed' || d.status === 'Dead') && (
                      <Button variant="quiet" disabled={retry.isPending} onClick={() => retry.mutate(d.id)}>Retry</Button>
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {retry.error && <ErrorNote message={(retry.error as ApiError).message} />}
    </Card>
  )
}
