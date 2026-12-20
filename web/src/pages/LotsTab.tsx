import { useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import {
  lotTone, verdictTone, type LotDetail, type LotRow, type NotifyResult, type ProductRow,
} from '../lib/commerce'
import { Field } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from '../components/ui'

const today = () => new Date().toISOString().slice(0, 10)

/** Day 19: supplier lots. Orders take from the lot that expires first; a lot traces to the orders and customers it
 *  reached, and a recall messages them through the send check. */
export function Lots({ info, canAddToStock }: { info: WorkspaceInfo; canAddToStock: boolean }) {
  const [open, setOpen] = useState<string | null>(null)
  const [show, setShow] = useState<'all' | 'active' | 'recalled'>('all')
  const lots = useQuery({ queryKey: ['commerce', info.slug, 'lots'], queryFn: () => api<LotRow[]>(ws(info.slug, '/commerce/lots')) })
  const rows = (lots.data ?? []).filter(l => show === 'all' || (show === 'recalled' ? l.state === 'Recalled' : l.state === 'Active'))
  const recalled = (lots.data ?? []).filter(l => l.state === 'Recalled').length

  return (
    <div className="space-y-4">
      {info.canManage && <ReceiveCard info={info} canAddToStock={canAddToStock} />}
      <div className="flex flex-wrap items-center gap-2">
        {(['all', 'active', 'recalled'] as const).map(s => (
          <button key={s} onClick={() => setShow(s)} aria-pressed={show === s}
            className={`rounded-full border px-3 py-1 text-label font-medium ${show === s ? 'border-brand text-brand' : 'border-line text-muted hover:text-ink'}`}>
            {s === 'all' ? 'All lots' : s === 'active' ? 'Active' : `Recalled${recalled ? ` (${recalled})` : ''}`}
          </button>
        ))}
      </div>
      {lots.isLoading && <SkeletonRows rows={4} />}
      {lots.error && <ErrorNote message={(lots.error as Error).message} />}
      {lots.data && rows.length === 0 && (
        <EmptyState title="No lots here" hint="Receive a supplier's batch above, or add sample lots for the sample catalogue." />
      )}
      {rows.length > 0 && (
        <div className="overflow-x-auto rounded-xl border border-line bg-surface">
          <table className="w-full min-w-[44rem] text-sm">
            <thead className="text-left text-label text-muted">
              <tr>
                <th className={th}>Lot</th><th className={th}>Product</th><th className={th}>Supplier</th><th className={th}>Best before</th>
                <th className={th}>Sold / received</th><th className={th}>State</th>
              </tr>
            </thead>
            <tbody>
              {rows.map(l => (
                <LotLine key={l.id} l={l} info={info} open={open === l.id} toggle={() => setOpen(open === l.id ? null : l.id)} />
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'

function ReceiveCard({ info, canAddToStock }: { info: WorkspaceInfo; canAddToStock: boolean }) {
  const qc = useQueryClient()
  const products = useQuery({
    queryKey: ['commerce', info.slug, 'products'], queryFn: () => api<ProductRow[]>(ws(info.slug, '/commerce/products')),
  })
  const blank = { variantId: '', code: '', supplier: '', supplierRef: '', receivedOn: today(), bestBefore: '', quantity: '', notes: '', addToStock: false }
  const [form, setForm] = useState(blank)
  const set = (k: keyof typeof blank, v: string | boolean) => setForm(f => ({ ...f, [k]: v }))
  const variants = (products.data ?? []).filter(p => !p.deleted).flatMap(p => p.variants.map(v => ({
    id: v.id, sample: p.sample, label: `${p.title}${v.title === 'Default Title' ? '' : ` · ${v.title}`}${v.sku ? ` (${v.sku})` : ''}`,
  })))
  const chosen = variants.find(v => v.id === form.variantId)
  const receive = useMutation({
    mutationFn: () => apiPost<LotRow>(ws(info.slug, '/commerce/lots'), {
      variantId: form.variantId || null, code: form.code || null, supplier: form.supplier, supplierRef: form.supplierRef || null,
      receivedOn: form.receivedOn || null, bestBefore: form.bestBefore || null, quantity: form.quantity === '' ? null : Number(form.quantity),
      notes: form.notes || null, addToStock: form.addToStock && !chosen?.sample,
    }),
    onSuccess: () => {
      setForm(f => ({ ...blank, supplier: f.supplier }))
      qc.invalidateQueries({ queryKey: ['commerce', info.slug] })
    },
  })
  const samples = useMutation({
    mutationFn: () => apiPost<{ added: number }>(ws(info.slug, '/commerce/lots/samples')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  const error = (receive.error ?? samples.error) as ApiError | null

  return (
    <Card title="Receive a lot">
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <div className="sm:col-span-2">
          <Field label="Product">
            <select className={fieldClass} value={form.variantId} onChange={e => set('variantId', e.target.value)}>
              <option value="">Choose a product…</option>
              {variants.map(v => <option key={v.id} value={v.id}>{v.label}{v.sample ? ' · sample' : ''}</option>)}
            </select>
          </Field>
        </div>
        <Field label="Quantity">
          <input className={fieldClass} type="number" min={1} value={form.quantity} onChange={e => set('quantity', e.target.value)} />
        </Field>
        <Field label="Lot number" hint="Left empty: SKU and day">
          <input className={fieldClass} value={form.code} maxLength={40} onChange={e => set('code', e.target.value)} />
        </Field>
        <Field label="Supplier">
          <input className={fieldClass} value={form.supplier} maxLength={120} onChange={e => set('supplier', e.target.value)} />
        </Field>
        <Field label="Supplier's batch number">
          <input className={fieldClass} value={form.supplierRef} maxLength={80} onChange={e => set('supplierRef', e.target.value)} />
        </Field>
        <Field label="Received">
          <input className={fieldClass} type="date" value={form.receivedOn} onChange={e => set('receivedOn', e.target.value)} />
        </Field>
        <Field label="Best before">
          <input className={fieldClass} type="date" value={form.bestBefore} onChange={e => set('bestBefore', e.target.value)} />
        </Field>
      </div>
      <div className="mt-3 flex flex-wrap items-center gap-3">
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={form.addToStock && !chosen?.sample} disabled={!canAddToStock || !!chosen?.sample}
            onChange={e => set('addToStock', e.target.checked)} />
          Add to the store's stock
          <span className="text-label text-muted">
            {!canAddToStock ? '(needs the Admin API and a sync)' : chosen?.sample ? '(sample products aren\'t in the store)' : ''}
          </span>
        </label>
        <Button disabled={receive.isPending || !form.variantId || !form.quantity || !form.supplier.trim()} onClick={() => receive.mutate()}>
          {receive.isPending ? 'Saving…' : 'Receive lot'}
        </Button>
        <Button variant="quiet" disabled={samples.isPending} onClick={() => samples.mutate()}>
          {samples.isPending ? 'Adding…' : 'Sample lots'}
        </Button>
      </div>
      {receive.data && <p className="mt-2 text-label" role="status">Lot {receive.data.code} received: {receive.data.received} of {receive.data.product}.</p>}
      {samples.data && <p className="mt-2 text-label" role="status">{samples.data.added} sample lots added{samples.data.added === 0 && ' (today\'s are there already)'}.</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </Card>
  )
}

function LotLine({ l, info, open, toggle }: { l: LotRow; info: WorkspaceInfo; open: boolean; toggle: () => void }) {
  return (
    <>
      <tr className="border-t border-line">
        <td className={td}>
          <button className="font-medium text-brand hover:underline" aria-expanded={open} onClick={toggle}>{l.code}</button>
          {l.sample && <span className="ml-1 text-label text-muted">sample</span>}
        </td>
        <td className={td}>
          {l.product}{l.variant && l.variant !== 'Default Title' && <span className="text-muted"> · {l.variant}</span>}
          {l.sku && <span className="block text-label text-muted">{l.sku}</span>}
        </td>
        <td className={td}>
          {l.supplier}{l.supplierRef && <span className="block text-label text-muted">{l.supplierRef}</span>}
        </td>
        <td className={`${td} whitespace-nowrap`}>{formatDate(l.bestBefore)}</td>
        <td className={td}>
          {l.allocated} / {l.received}
          <span className="block text-label text-muted">{l.orders} {l.orders === 1 ? 'order' : 'orders'} · {l.customers} {l.customers === 1 ? 'customer' : 'customers'}</span>
        </td>
        <td className={td}><Chip tone={lotTone(l.state)}>{l.state}</Chip></td>
      </tr>
      {open && (
        <tr className="bg-sunken">
          <td colSpan={6} className="px-4 py-3"><LotPanel id={l.id} info={info} /></td>
        </tr>
      )}
    </>
  )
}

function LotPanel({ id, info }: { id: string; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const detail = useQuery({ queryKey: ['commerce', info.slug, 'lot', id], queryFn: () => api<LotDetail>(ws(info.slug, `/commerce/lots/${id}`)) })
  const [reason, setReason] = useState('')
  const [confirming, setConfirming] = useState(false)
  const recall = useMutation({
    mutationFn: () => apiPost<LotDetail>(ws(info.slug, `/commerce/lots/${id}/recall`), { reason }),
    onSuccess: () => { setConfirming(false); qc.invalidateQueries({ queryKey: ['commerce', info.slug] }) },
  })
  if (detail.isLoading) return <SkeletonRows rows={2} />
  if (detail.error) return <ErrorNote message={(detail.error as Error).message} />
  const d = detail.data!
  const l = d.lot
  const recallError = recall.error as ApiError | null
  const live = d.trace.filter(t => !t.cancelled)

  return (
    <div className="space-y-3 text-sm">
      <p className="text-label text-muted">
        Received {formatDate(l.receivedOn)} · {l.remaining} left in stock{l.notes && ` · ${l.notes}`}
      </p>
      {l.state === 'Recalled' && (
        <p className="rounded-lg border border-bad/40 p-2">
          <span className="font-medium text-bad">Recalled</span> {l.recalledAt && formatDateTime(l.recalledAt)}
          {l.recalledBy && ` by ${l.recalledBy}`}: {l.recallReason}
        </p>
      )}

      <div>
        <p className="font-medium">Where it went</p>
        {d.trace.length === 0 ? (
          <p className="text-muted">No order has taken from this lot yet.</p>
        ) : (
          <ul className="mt-1 space-y-1">
            {d.trace.map(t => (
              <li key={t.orderId} className={t.cancelled ? 'text-muted line-through' : ''}>
                {t.quantity} × in {t.order} · {formatDateTime(t.placedAt)} ·{' '}
                {t.contactId ? <Link to={`/contacts/${t.contactId}`} className="text-brand hover:underline">{t.customer}</Link> : <span>{t.email ?? 'no contact'}</span>}
                {(t.email || t.phone) && <span className="text-label text-muted"> {[t.email, t.phone].filter(Boolean).join(' · ')}</span>}
              </li>
            ))}
          </ul>
        )}
      </div>

      {info.canManage && l.state !== 'Recalled' && (
        <div className="space-y-2">
          {!confirming ? (
            <Button variant="danger" onClick={() => setConfirming(true)}>Recall this lot…</Button>
          ) : (
            <div className="space-y-2 rounded-lg border border-line p-3">
              <p>
                Recalling stops {l.code} being used for new orders and alerts the team. It reached {live.length}{' '}
                {live.length === 1 ? 'order' : 'orders'}; customers are messaged in the next step, after you check the wording.
              </p>
              <Field label="Reason">
                <input className={fieldClass} value={reason} maxLength={300} onChange={e => setReason(e.target.value)}
                  placeholder="Supplier found a packing fault in this batch" />
              </Field>
              <div className="flex gap-2">
                <Button variant="danger" disabled={recall.isPending || reason.trim().length < 3} onClick={() => recall.mutate()}>
                  {recall.isPending ? 'Recalling…' : 'Recall'}
                </Button>
                <Button variant="quiet" onClick={() => { setConfirming(false); recall.reset() }}>Cancel</Button>
              </div>
            </div>
          )}
          {recallError && <ErrorNote message={recallError.message} details={recallError.details} />}
        </div>
      )}

      {info.canManage && l.state === 'Recalled' && live.length > 0 && <NotifyCard d={d} info={info} />}

      {d.notices.length > 0 && (
        <div>
          <p className="font-medium">Recall messages</p>
          <ul className="mt-1 space-y-1">
            {d.notices.map((n, i) => (
              <li key={i} className="flex flex-wrap items-center gap-2">
                <Chip tone={verdictTone(n.verdict)}>{n.verdict === 'Allowed' ? 'Queued' : n.verdict}</Chip>
                <span>{n.customer ?? 'Contact'} · {n.channel}</span>
                <span className="text-label text-muted">{n.reason} · {formatDateTime(n.at)}</span>
              </li>
            ))}
          </ul>
          {d.notices.some(n => n.verdict === 'Blocked') && (
            <p className="mt-1 text-label text-warn">
              The send check blocked some messages (no consent or no address). Reach those customers another way: their email and
              phone are listed above.
            </p>
          )}
        </div>
      )}
    </div>
  )
}

function NotifyCard({ d, info }: { d: LotDetail; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [channel, setChannel] = useState<'Email' | 'Sms'>('Email')
  const [subject, setSubject] = useState(d.defaultSubject)
  const [message, setMessage] = useState(d.defaultMessage)
  const send = useMutation({
    mutationFn: () => apiPost<NotifyResult>(ws(info.slug, `/commerce/lots/${d.lot.id}/notify`), { channel, subject, message }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'lot', d.lot.id] }),
  })
  const error = send.error as ApiError | null
  const r = send.data
  const people = new Set(d.trace.filter(t => !t.cancelled && t.contactId).map(t => t.contactId)).size
  return (
    <div className="space-y-2 rounded-lg border border-line p-3">
      <p className="font-medium">Message the customers</p>
      <p className="text-label text-muted">
        One message per customer, through the send check: consent, an address, and texting hours for SMS. A customer already queued
        or waiting on this channel isn't sent it twice. Fields: {'{first_name}'} {'{product}'} {'{lot}'} {'{order}'} {'{best_before}'}.
      </p>
      <div className="flex flex-wrap gap-3">
        {(['Email', 'Sms'] as const).map(c => (
          <label key={c} className="flex items-center gap-1 text-sm">
            <input type="radio" name={`ch-${d.lot.id}`} checked={channel === c} onChange={() => setChannel(c)} /> {c === 'Sms' ? 'SMS' : 'Email'}
          </label>
        ))}
      </div>
      {channel === 'Email' && (
        <Field label="Subject">
          <input className={fieldClass} value={subject} maxLength={150} onChange={e => setSubject(e.target.value)} />
        </Field>
      )}
      <Field label="Message" hint={`${message.length} / 1000`}>
        <textarea className={`${fieldClass} min-h-24`} value={message} maxLength={1000} onChange={e => setMessage(e.target.value)} />
      </Field>
      <Button disabled={send.isPending || !message.trim()} onClick={() => send.mutate()}>
        {send.isPending ? 'Sending…' : `Send to ${people} ${people === 1 ? 'customer' : 'customers'}`}
      </Button>
      {r && (
        <p className="text-label" role="status">
          {r.queued} queued · {r.deferred} deferred · {r.blocked} blocked
          {r.alreadyNotified > 0 && ` · ${r.alreadyNotified} already messaged`}{r.noContact > 0 && ` · ${r.noContact} orders with no contact`}.
        </p>
      )}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </div>
  )
}
