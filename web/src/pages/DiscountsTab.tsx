import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import {
  kindLabel, kindTone, money, shopDiscountsUrl, suggestionState, suggestionTone,
  type ApproveResult, type FindResult, type SuggestionRow,
} from '../lib/commerce'
import { Field } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from '../components/ui'

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'

/** Day 21: discount codes GrowthDesk suggests from sales, stock and lots. The rules find them and set the figure; the AI (when on)
 *  words them and may move the figure a little; a manager approves, and the code is created in Shopify (or by hand). */
export function Suggestions({ info, shopDomain, adminApi }: { info: WorkspaceInfo; shopDomain: string | null; adminApi: boolean }) {
  const qc = useQueryClient()
  const key = ['commerce', info.slug, 'suggestions']
  const list = useQuery({ queryKey: key, queryFn: () => api<SuggestionRow[]>(ws(info.slug, '/commerce/suggestions')) })
  const find = useMutation({
    mutationFn: () => apiPost<FindResult>(ws(info.slug, '/commerce/suggestions/find')),
    onSuccess: () => qc.invalidateQueries({ queryKey: key }),
  })
  const samples = useMutation({
    mutationFn: () => apiPost<FindResult>(ws(info.slug, '/commerce/suggestions/samples')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  const run = find.data ?? samples.data
  const error = (find.error ?? samples.error) as ApiError | null
  const rows = list.data ?? []
  const waiting = rows.filter(s => s.status === 'Pending')
  const done = rows.filter(s => s.status !== 'Pending')

  return (
    <div className="space-y-4">
      <Card title="Discount suggestions">
        <p className="text-sm text-muted">
          GrowthDesk looks once a day for stock worth a discount code: units that won't sell before their best-before date, far more stock
          than is selling, and sales that have halved. It never discounts a product low on stock, never goes above 30%, and suggests one
          code per product at a time. With AI on, the model writes the reason and the customer line and may move the figure by up to 5
          points; nothing reaches the store until a manager approves it.
        </p>
        {info.canManage && (
          <div className="mt-3 flex flex-wrap gap-2">
            <Button disabled={find.isPending} onClick={() => { samples.reset(); find.mutate() }}>{find.isPending ? 'Looking…' : 'Find suggestions now'}</Button>
            <Button variant="quiet" disabled={samples.isPending} onClick={() => { find.reset(); samples.mutate() }}>
              {samples.isPending ? 'Adding…' : 'Sample suggestions'}
            </Button>
          </div>
        )}
        {!adminApi && (
          <p className="mt-2 text-label text-muted">
            The Admin API isn't connected, so approved codes are marked to be created in Shopify by hand.
          </p>
        )}
        {run && (
          <div className="mt-3 text-label" role="status">
            <p className="font-medium">{run.summary}</p>
            {run.lines.length > 0 && <ul className="mt-1 list-disc pl-5 text-muted">{run.lines.map(l => <li key={l}>{l}</li>)}</ul>}
          </div>
        )}
        {error && <ErrorNote message={error.message} details={error.details} />}
      </Card>

      {list.isLoading ? <SkeletonRows /> : list.error ? <ErrorNote message={(list.error as ApiError).message} /> : (
        <>
          {waiting.length === 0
            ? <EmptyState title="Nothing waiting for approval" hint="Find suggestions now, or add the samples to see how it works." />
            : (
              <div className="grid gap-4 lg:grid-cols-2">
                {waiting.map(s => <Waiting key={s.id} info={info} s={s} adminApi={adminApi} />)}
              </div>
            )}
          {done.length > 0 && <History rows={done} shopDomain={shopDomain} />}
        </>
      )}
    </div>
  )
}

function Facts({ s }: { s: SuggestionRow }) {
  return (
    <ul className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-label text-muted">
      <li>{s.stock} in stock</li>
      <li>{s.sold30} sold in 30 days ({s.soldPrev30} the 30 before)</li>
      {s.expiringUnits > 0 && s.bestBefore && <li>{s.expiringUnits} best before {formatDate(s.bestBefore)}</li>}
    </ul>
  )
}

function Waiting({ info, s, adminApi }: { info: WorkspaceInfo; s: SuggestionRow; adminApi: boolean }) {
  const qc = useQueryClient()
  const [percent, setPercent] = useState(String(s.percent))
  const [days, setDays] = useState(String(s.days))
  const [code, setCode] = useState(s.code)
  const [note, setNote] = useState('')
  const done = () => qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'suggestions'] })
  const approve = useMutation({
    mutationFn: () => apiPost<ApproveResult>(ws(info.slug, `/commerce/suggestions/${s.id}/approve`),
      { percent: Number(percent), days: Number(days), code }),
    onSuccess: done,
  })
  const reject = useMutation({
    mutationFn: () => apiPost<SuggestionRow>(ws(info.slug, `/commerce/suggestions/${s.id}/reject`), { note: note || null }),
    onSuccess: done,
  })
  const error = (approve.error ?? reject.error) as ApiError | null
  const busy = approve.isPending || reject.isPending

  return (
    <Card>
      <div className="flex flex-wrap items-center gap-2">
        <h3 className="font-semibold">{s.productTitle}</h3>
        <Chip tone={kindTone(s.kind)}>{kindLabel(s.kind)}</Chip>
        {s.sample && <span className="text-label text-muted">sample</span>}
      </div>
      <p className="mt-2 text-sm">{s.reason}</p>
      <Facts s={s} />
      <p className="mt-3 rounded-md bg-sunken px-3 py-2 text-sm">“{s.pitch}”</p>
      <p className="mt-1 text-label text-muted">
        {s.by === 'ai' ? `Worded by ${s.model ?? 'AI'}` : 'Worded by the rules'}
        {s.percent !== s.rulePercent && ` · the rules said ${s.rulePercent}%`}
        {s.costUsd !== null && s.costUsd > 0 && ` · about $${s.costUsd.toFixed(4)}`}
        {s.note && ` · ${s.note}`}
      </p>

      {info.canManage ? (
        <div className="mt-3 space-y-3">
          <div className="grid grid-cols-3 gap-2">
            <Field label="Percent off"><input className={fieldClass} type="number" min={5} max={30} value={percent} onChange={e => setPercent(e.target.value)} /></Field>
            <Field label="Days" hint={`Up to ${s.maxDays}`}>
              <input className={fieldClass} type="number" min={1} max={s.maxDays} value={days} onChange={e => setDays(e.target.value)} />
            </Field>
            <Field label="Code"><input className={fieldClass} value={code} onChange={e => setCode(e.target.value.toUpperCase())} /></Field>
          </div>
          <div className="flex flex-wrap items-end gap-2">
            <Button disabled={busy} onClick={() => approve.mutate()}>
              {approve.isPending ? 'Approving…' : s.sample || !adminApi ? 'Approve' : 'Approve and create in Shopify'}
            </Button>
            <input className={`${fieldClass} w-48`} placeholder="Why not (optional)" value={note} onChange={e => setNote(e.target.value)} aria-label="Why not" />
            <Button variant="quiet" disabled={busy} onClick={() => reject.mutate()}>{reject.isPending ? 'Rejecting…' : 'Reject'}</Button>
          </div>
          {approve.data && <p className="text-label" role="status">{approve.data.message}</p>}
          {error && <ErrorNote message={error.message} details={error.details} />}
        </div>
      ) : (
        <p className="mt-3 text-label text-muted">{s.percent}% off for {s.days} days with code {s.code}, waiting for a manager.</p>
      )}
    </Card>
  )
}

function History({ rows, shopDomain }: { rows: SuggestionRow[]; shopDomain: string | null }) {
  return (
    <Card title="Approved and rejected">
      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <thead className="text-label text-muted">
            <tr><th className={th}>Code</th><th className={th}>Product</th><th className={th}>Offer</th><th className={th}>Used</th><th className={th}>State</th></tr>
          </thead>
          <tbody>
            {rows.map(s => (
              <tr key={s.id} className="border-t border-line">
                <td className={td}>
                  <span className="font-mono">{s.code}</span>
                  <span className="block text-label text-muted">{kindLabel(s.kind)}{s.sample ? ' · sample' : ''}</span>
                </td>
                <td className={td}>{s.productTitle}</td>
                <td className={td}>
                  {s.percent}% off for {s.days} {s.days === 1 ? 'day' : 'days'}
                  {s.endsAt && <span className="block text-label text-muted">{formatDate(s.startsAt)} to {formatDate(s.endsAt)}</span>}
                </td>
                <td className={td}>
                  {s.status === 'Rejected' ? '—' : `${s.orders} ${s.orders === 1 ? 'order' : 'orders'}`}
                  {s.orders > 0 && <span className="block text-label text-muted">{money(s.sales, s.currency)} goods sold · {money(s.given, s.currency)} off</span>}
                </td>
                <td className={td}>
                  <Chip tone={suggestionTone(s)}>{suggestionState(s)}</Chip>
                  <span className="block text-label text-muted">
                    {s.reviewedBy && s.reviewedAt && `${s.reviewedBy}, ${formatDateTime(s.reviewedAt)}`}
                    {s.reviewNote && ` · ${s.reviewNote}`}
                  </span>
                  {suggestionState(s) === 'Create by hand' && shopDomain && (
                    <a className="text-label text-brand hover:underline" href={shopDiscountsUrl(shopDomain)} target="_blank" rel="noreferrer">
                      Create it in Shopify: amount off products, {s.percent}%, code {s.code}
                    </a>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </Card>
  )
}
