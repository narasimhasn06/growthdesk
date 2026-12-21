import { useRef, useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { QRCodeSVG } from 'qrcode.react'
import { api, apiPost, apiSend, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import {
  commissionTone, dueText, money, reorderTone,
  type AccountRow, type CandidateRow, type CheckResult, type CommissionRow, type CommissionStatus, type ReminderResult, type RepRow,
} from '../lib/commerce'
import { Field } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from '../components/ui'

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'

// ---------------------------------------------------------------- wholesale accounts

/** Day 20: trade buyers who reorder. The rhythm is set by hand or learned from their orders; the team is alerted once
 *  when an account falls due, and the buyer can be sent a reminder through the send check. */
export function Wholesale({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const accounts = useQuery({ queryKey: ['commerce', info.slug, 'wholesale'], queryFn: () => api<AccountRow[]>(ws(info.slug, '/commerce/wholesale')) })
  const reps = useQuery({ queryKey: ['commerce', info.slug, 'reps'], queryFn: () => api<RepRow[]>(ws(info.slug, '/commerce/reps')) })
  const [open, setOpen] = useState<string | null>(null)
  const check = useMutation({
    mutationFn: () => apiPost<CheckResult>(ws(info.slug, '/commerce/wholesale/check')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'wholesale'] }),
  })
  const samples = useMutation({
    mutationFn: () => apiPost<{ reps: number; accounts: number; orders: number }>(ws(info.slug, '/commerce/wholesale/samples')),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug] }),
  })
  const error = (check.error ?? samples.error) as ApiError | null
  const due = (accounts.data ?? []).filter(a => a.state === 'Overdue' || a.state === 'Due today').length

  return (
    <div className="space-y-4">
      {info.canManage && (
        <div className="grid gap-4 lg:grid-cols-2">
          <AddAccount info={info} reps={reps.data ?? []} />
          <Card title="Reorders">
            <p className="text-sm text-muted">
              GrowthDesk checks every hour and tells the team once when an account falls due. Check now to see it, or add the samples: two reps,
              two trade buyers with their order history, and a shop order with a rep's code.
            </p>
            <div className="mt-3 flex flex-wrap gap-2">
              <Button disabled={check.isPending} onClick={() => check.mutate()}>{check.isPending ? 'Checking…' : 'Check reorders now'}</Button>
              <Button variant="quiet" disabled={samples.isPending} onClick={() => samples.mutate()}>
                {samples.isPending ? 'Adding…' : 'Sample wholesale'}
              </Button>
            </div>
            {check.data && <p className="mt-2 text-label" role="status">{check.data.due} due · {check.data.summary}</p>}
            {samples.data && (
              <p className="mt-2 text-label" role="status">
                {samples.data.accounts} accounts added, {samples.data.orders} {samples.data.orders === 1 ? 'order' : 'orders'} sent.
              </p>
            )}
            {error && <ErrorNote message={error.message} details={error.details} />}
          </Card>
        </div>
      )}
      {due > 0 && <Chip tone="bad">{due} {due === 1 ? 'account is' : 'accounts are'} due to reorder</Chip>}
      {accounts.isLoading && <SkeletonRows rows={3} />}
      {accounts.error && <ErrorNote message={(accounts.error as Error).message} />}
      {accounts.data?.length === 0 && (
        <EmptyState title="No wholesale accounts yet" hint="Mark a customer who buys for a business as a wholesale account, or add the samples." />
      )}
      {!!accounts.data?.length && (
        <div className="overflow-x-auto rounded-xl border border-line bg-surface">
          <table className="w-full min-w-[46rem] text-sm">
            <thead className="text-left text-label text-muted">
              <tr>
                <th className={th}>Account</th><th className={th}>Rep</th><th className={th}>Rhythm</th><th className={th}>Last order</th>
                <th className={th}>Next order</th>
              </tr>
            </thead>
            <tbody>
              {accounts.data.map(a => (
                <AccountLine key={a.id} a={a} info={info} reps={reps.data ?? []} open={open === a.id} toggle={() => setOpen(open === a.id ? null : a.id)} />
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

function AddAccount({ info, reps }: { info: WorkspaceInfo; reps: RepRow[] }) {
  const qc = useQueryClient()
  const candidates = useQuery({
    queryKey: ['commerce', info.slug, 'wholesale', 'candidates'],
    queryFn: () => api<CandidateRow[]>(ws(info.slug, '/commerce/wholesale/candidates')),
  })
  const blank = { contactId: '', businessName: '', repId: '', every: '', terms: '' }
  const [form, setForm] = useState(blank)
  const set = (k: keyof typeof blank, v: string) => setForm(f => ({ ...f, [k]: v }))
  const save = useMutation({
    mutationFn: () => apiPost<AccountRow>(ws(info.slug, '/commerce/wholesale'), {
      contactId: form.contactId || null, businessName: form.businessName, repId: form.repId || null,
      reorderEveryDays: form.every === '' ? null : Number(form.every), terms: form.terms || null,
    }),
    onSuccess: () => { setForm(blank); qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'wholesale'] }) },
  })
  const error = save.error as ApiError | null
  return (
    <Card title="Add a wholesale account">
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="Customer" hint="Customers with orders">
          <select className={fieldClass} value={form.contactId} onChange={e => set('contactId', e.target.value)}>
            <option value="">Choose a customer…</option>
            {(candidates.data ?? []).map(c => (
              <option key={c.contactId} value={c.contactId}>{c.name}{c.email ? ` · ${c.email}` : ''} ({c.orders} {c.orders === 1 ? 'order' : 'orders'})</option>
            ))}
          </select>
        </Field>
        <Field label="Business name">
          <input className={fieldClass} value={form.businessName} maxLength={120} onChange={e => set('businessName', e.target.value)} />
        </Field>
        <Field label="Rep">
          <select className={fieldClass} value={form.repId} onChange={e => set('repId', e.target.value)}>
            <option value="">No rep</option>
            {reps.filter(r => r.active).map(r => <option key={r.id} value={r.id}>{r.name} ({r.code})</option>)}
          </select>
        </Field>
        <Field label="Reorder every (days)" hint="Leave empty to learn it from their orders">
          <input className={fieldClass} type="number" min={1} max={365} value={form.every} onChange={e => set('every', e.target.value)} />
        </Field>
        <Field label="Terms">
          <input className={fieldClass} value={form.terms} maxLength={40} placeholder="Net 30" onChange={e => set('terms', e.target.value)} />
        </Field>
      </div>
      <Button className="mt-3" disabled={save.isPending || !form.contactId || form.businessName.trim().length < 2} onClick={() => save.mutate()}>
        {save.isPending ? 'Saving…' : 'Add account'}
      </Button>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </Card>
  )
}

function AccountLine({ a, info, reps, open, toggle }: { a: AccountRow; info: WorkspaceInfo; reps: RepRow[]; open: boolean; toggle: () => void }) {
  return (
    <>
      <tr className="border-t border-line">
        <td className={td}>
          <button className="font-medium text-brand hover:underline" aria-expanded={open} onClick={toggle}>{a.businessName}</button>
          {a.sample && <span className="ml-1 text-label text-muted">sample</span>}
          <span className="block text-label text-muted">
            <Link to={`/contacts/${a.contactId}`} className="hover:underline">{a.customer ?? a.email}</Link>{a.terms && ` · ${a.terms}`}
          </span>
        </td>
        <td className={td}>{a.rep ?? <span className="text-muted">—</span>}</td>
        <td className={td}>{a.everyDays ? `every ${a.everyDays} days` : '—'}{a.learned && a.everyDays && <span className="block text-label text-muted">learned</span>}</td>
        <td className={td}>
          {a.lastOrder ?? '—'}
          {a.lastOrderOn && <span className="block text-label text-muted">{formatDate(a.lastOrderOn)} · {a.orders} {a.orders === 1 ? 'order' : 'orders'}</span>}
        </td>
        <td className={td}>
          <Chip tone={reorderTone(a.state)}>{a.state}</Chip>
          {a.dueOn && <span className="block text-label text-muted">{formatDate(a.dueOn)} · {dueText(a)}</span>}
        </td>
      </tr>
      {open && (
        <tr className="bg-sunken">
          <td colSpan={5} className="px-4 py-3"><AccountPanel a={a} info={info} reps={reps} /></td>
        </tr>
      )}
    </>
  )
}

function AccountPanel({ a, info, reps }: { a: AccountRow; info: WorkspaceInfo; reps: RepRow[] }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({ businessName: a.businessName, repId: a.repId ?? '', every: a.learned ? '' : String(a.everyDays ?? ''), terms: a.terms ?? '', active: a.active })
  const [channel, setChannel] = useState<'Email' | 'Sms'>('Email')
  const [message, setMessage] = useState(a.defaultReminder)
  const save = useMutation({
    mutationFn: () => apiSend<AccountRow>('PUT', ws(info.slug, `/commerce/wholesale/${a.id}`), {
      businessName: form.businessName, repId: form.repId || null, reorderEveryDays: form.every === '' ? null : Number(form.every),
      terms: form.terms || null, notes: a.notes, active: form.active,
    }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'wholesale'] }),
  })
  const remind = useMutation({
    mutationFn: () => apiPost<ReminderResult>(ws(info.slug, `/commerce/wholesale/${a.id}/remind`), { channel, message }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['commerce', info.slug, 'wholesale'] }),
  })
  const error = (save.error ?? remind.error) as ApiError | null
  return (
    <div className="space-y-3 text-sm">
      <p className="text-label text-muted">
        {a.email}{a.phone && ` · ${a.phone}`}
        {a.lastAlertedAt && ` · team alerted ${formatDateTime(a.lastAlertedAt)}`}
        {a.lastRemindedAt && ` · buyer reminded ${formatDateTime(a.lastRemindedAt)}`}
      </p>
      {info.canManage && (
        <div className="grid gap-4 lg:grid-cols-2">
          <div className="space-y-2 rounded-lg border border-line p-3">
            <p className="font-medium">Account</p>
            <div className="grid gap-2 sm:grid-cols-2">
              <Field label="Business name">
                <input className={fieldClass} value={form.businessName} maxLength={120} onChange={e => setForm(f => ({ ...f, businessName: e.target.value }))} />
              </Field>
              <Field label="Rep">
                <select className={fieldClass} value={form.repId} onChange={e => setForm(f => ({ ...f, repId: e.target.value }))}>
                  <option value="">No rep</option>
                  {reps.map(r => <option key={r.id} value={r.id}>{r.name} ({r.code}){r.active ? '' : ' · inactive'}</option>)}
                </select>
              </Field>
              <Field label="Reorder every (days)" hint="Empty: learned from their orders">
                <input className={fieldClass} type="number" min={1} max={365} value={form.every} onChange={e => setForm(f => ({ ...f, every: e.target.value }))} />
              </Field>
              <Field label="Terms">
                <input className={fieldClass} value={form.terms} maxLength={40} onChange={e => setForm(f => ({ ...f, terms: e.target.value }))} />
              </Field>
            </div>
            <label className="flex items-center gap-2"><input type="checkbox" checked={form.active} onChange={e => setForm(f => ({ ...f, active: e.target.checked }))} /> Active</label>
            <Button variant="quiet" disabled={save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save'}</Button>
          </div>
          <div className="space-y-2 rounded-lg border border-line p-3">
            <p className="font-medium">Send a reorder reminder</p>
            <p className="text-label text-muted">Through the send check: consent, an address, and texting hours for SMS. Fields: {'{first_name}'} {'{business}'} {'{days}'} {'{order}'}.</p>
            <div className="flex gap-3">
              {(['Email', 'Sms'] as const).map(c => (
                <label key={c} className="flex items-center gap-1"><input type="radio" name={`rc-${a.id}`} checked={channel === c} onChange={() => setChannel(c)} /> {c === 'Sms' ? 'SMS' : 'Email'}</label>
              ))}
            </div>
            <textarea className={`${fieldClass} min-h-20`} value={message} maxLength={1000} onChange={e => setMessage(e.target.value)} aria-label="Reminder message" />
            <Button disabled={remind.isPending || !a.lastOrder || !message.trim()} onClick={() => remind.mutate()}>{remind.isPending ? 'Sending…' : 'Send reminder'}</Button>
            {remind.data && (
              <p className="text-label" role="status">
                <Chip tone={remind.data.verdict === 'Allowed' ? 'ok' : remind.data.verdict === 'Deferred' ? 'info' : 'bad'}>
                  {remind.data.verdict === 'Allowed' ? 'Queued' : remind.data.verdict}
                </Chip>{' '}{remind.data.status}
              </p>
            )}
          </div>
        </div>
      )}
      {error && <ErrorNote message={error.message} details={error.details} />}
    </div>
  )
}

// ---------------------------------------------------------------- reps and commissions

/** Day 20: sales reps, their codes and QR codes, and what each order earns them. */
export function Reps({ info }: { info: WorkspaceInfo }) {
  const reps = useQuery({ queryKey: ['commerce', info.slug, 'reps'], queryFn: () => api<RepRow[]>(ws(info.slug, '/commerce/reps')) })
  return (
    <div className="space-y-4">
      {info.canManage && <RepForm info={info} />}
      {reps.isLoading && <SkeletonRows rows={2} />}
      {reps.error && <ErrorNote message={(reps.error as Error).message} />}
      {reps.data?.length === 0 && <EmptyState title="No reps yet" hint="Add a rep with a code, or add the wholesale samples on the Wholesale tab." />}
      <div className="grid gap-3 lg:grid-cols-2">
        {(reps.data ?? []).map(r => <RepCard key={r.id} r={r} info={info} />)}
      </div>
      <Commissions info={info} reps={reps.data ?? []} />
    </div>
  )
}

function RepForm({ info, rep, done }: { info: WorkspaceInfo; rep?: RepRow; done?: () => void }) {
  const qc = useQueryClient()
  const [form, setForm] = useState({
    name: rep?.name ?? '', email: rep?.email ?? '', code: rep?.code ?? '', percent: rep ? String(rep.commissionPercent) : '', active: rep?.active ?? true,
  })
  const save = useMutation({
    mutationFn: () => {
      const body = { name: form.name, email: form.email || null, code: form.code, commissionPercent: form.percent === '' ? null : Number(form.percent), active: form.active }
      return rep ? apiSend<RepRow>('PUT', ws(info.slug, `/commerce/reps/${rep.id}`), body) : apiPost<RepRow>(ws(info.slug, '/commerce/reps'), body)
    },
    onSuccess: () => {
      if (!rep) setForm({ name: '', email: '', code: '', percent: '', active: true })
      qc.invalidateQueries({ queryKey: ['commerce', info.slug] })
      done?.()
    },
  })
  const error = save.error as ApiError | null
  const body = (
    <>
      <div className="grid gap-3 sm:grid-cols-4">
        <Field label="Name"><input className={fieldClass} value={form.name} maxLength={80} onChange={e => setForm(f => ({ ...f, name: e.target.value }))} /></Field>
        <Field label="Email"><input className={fieldClass} type="email" value={form.email} onChange={e => setForm(f => ({ ...f, email: e.target.value }))} /></Field>
        <Field label="Code" hint="The discount code in Shopify">
          <input className={`${fieldClass} uppercase`} value={form.code} maxLength={30} placeholder="RIYA10" onChange={e => setForm(f => ({ ...f, code: e.target.value }))} />
        </Field>
        <Field label="Commission %">
          <input className={fieldClass} type="number" min={0} max={50} step={0.5} value={form.percent} onChange={e => setForm(f => ({ ...f, percent: e.target.value }))} />
        </Field>
      </div>
      <div className="mt-3 flex flex-wrap items-center gap-3">
        {rep && <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={form.active} onChange={e => setForm(f => ({ ...f, active: e.target.checked }))} /> Active</label>}
        <Button disabled={save.isPending || form.name.trim().length < 2 || form.code.trim().length < 3 || form.percent === ''} onClick={() => save.mutate()}>
          {save.isPending ? 'Saving…' : rep ? 'Save' : 'Add rep'}
        </Button>
        {rep && <Button variant="quiet" onClick={done}>Cancel</Button>}
        {rep && <span className="text-label text-muted">A new rate applies to new orders; earlier orders keep theirs.</span>}
      </div>
      {error && <ErrorNote message={error.message} details={error.details} />}
    </>
  )
  return rep ? <div className="mt-3 border-t border-line pt-3">{body}</div> : <Card title="Add a rep">{body}</Card>
}

function RepCard({ r, info }: { r: RepRow; info: WorkspaceInfo }) {
  const [editing, setEditing] = useState(false)
  const [copied, setCopied] = useState(false)
  const qr = useRef<HTMLDivElement>(null)
  const download = () => {
    const svg = qr.current?.querySelector('svg')
    if (!svg) return
    const url = URL.createObjectURL(new Blob([new XMLSerializer().serializeToString(svg)], { type: 'image/svg+xml' }))
    const link = document.createElement('a')
    link.href = url
    link.download = `${r.code}-qr.svg`
    link.click()
    URL.revokeObjectURL(url)
  }
  return (
    <Card className={r.active ? '' : 'opacity-60'}>
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="space-y-1">
          <p className="flex flex-wrap items-center gap-2">
            <span className="font-medium">{r.name}</span>
            <Chip tone="info">{r.code}</Chip>
            <Chip>{r.commissionPercent}%</Chip>
            {!r.active && <Chip tone="bad">Inactive</Chip>}
            {r.sample && <span className="text-label text-muted">sample</span>}
          </p>
          {r.email && <p className="text-label text-muted">{r.email}</p>}
          <p className="text-label text-muted">{r.orders} {r.orders === 1 ? 'order' : 'orders'} · {r.accounts} wholesale {r.accounts === 1 ? 'account' : 'accounts'}</p>
          {r.totals.map(t => (
            <p key={t.currency} className="text-sm">
              {money(t.sales, t.currency)} goods sold · <span className="text-info">{money(t.pending, t.currency)} pending</span> · {money(t.paid, t.currency)} paid
            </p>
          ))}
          {r.link && (
            <p className="flex flex-wrap items-center gap-2 text-label">
              <code className="break-all rounded bg-sunken px-1">{r.link}</code>
              <button className="font-medium text-brand hover:underline" onClick={() => { void navigator.clipboard.writeText(r.link!); setCopied(true) }}>
                {copied ? 'Copied' : 'Copy'}
              </button>
            </p>
          )}
        </div>
        {r.link && (
          <div className="flex flex-col items-center gap-1">
            <div ref={qr} className="rounded-lg bg-white p-2"><QRCodeSVG value={r.link} size={112} /></div>
            <button className="text-label font-medium text-brand hover:underline" onClick={download}>Download QR</button>
          </div>
        )}
      </div>
      {info.canManage && !editing && <button className="mt-2 text-label font-medium text-brand hover:underline" onClick={() => setEditing(true)}>Edit</button>}
      {editing && <RepForm info={info} rep={r} done={() => setEditing(false)} />}
    </Card>
  )
}

function Commissions({ info, reps }: { info: WorkspaceInfo; reps: RepRow[] }) {
  const qc = useQueryClient()
  const [status, setStatus] = useState<CommissionStatus | ''>('Pending')
  const [repId, setRepId] = useState('')
  const [picked, setPicked] = useState<string[]>([])
  const params = new URLSearchParams()
  if (status) params.set('status', status)
  if (repId) params.set('repId', repId)
  const list = useQuery({
    queryKey: ['commerce', info.slug, 'commissions', status, repId],
    queryFn: () => api<CommissionRow[]>(ws(info.slug, `/commerce/commissions?${params}`)),
  })
  const pay = useMutation({
    mutationFn: () => apiPost<{ paid: number; skipped: number }>(ws(info.slug, '/commerce/commissions/pay'), { ids: picked }),
    onSuccess: () => { setPicked([]); qc.invalidateQueries({ queryKey: ['commerce', info.slug] }) },
  })
  const error = pay.error as ApiError | null
  const pending = (list.data ?? []).filter(c => c.status === 'Pending')
  const toggle = (id: string) => setPicked(p => (p.includes(id) ? p.filter(x => x !== id) : [...p, id]))

  return (
    <Card title="Commissions">
      <div className="flex flex-wrap items-center gap-2">
        <div className="w-40">
          <select className={fieldClass} value={status} onChange={e => { setStatus(e.target.value as CommissionStatus | ''); setPicked([]) }} aria-label="Status">
            <option value="">Every status</option><option>Pending</option><option>Paid</option><option>Void</option>
          </select>
        </div>
        <div className="w-56">
          <select className={fieldClass} value={repId} onChange={e => { setRepId(e.target.value); setPicked([]) }} aria-label="Rep">
            <option value="">Every rep</option>
            {reps.map(r => <option key={r.id} value={r.id}>{r.name} ({r.code})</option>)}
          </select>
        </div>
        {info.canManage && pending.length > 0 && (
          <>
            <button className="text-label font-medium text-brand hover:underline"
              onClick={() => setPicked(picked.length === pending.length ? [] : pending.map(c => c.id))}>
              {picked.length === pending.length ? 'Clear' : 'Pick all pending'}
            </button>
            <Button disabled={pay.isPending || picked.length === 0} onClick={() => pay.mutate()}>
              {pay.isPending ? 'Saving…' : `Mark ${picked.length} paid`}
            </Button>
          </>
        )}
      </div>
      {pay.data && <p className="mt-2 text-label" role="status">{pay.data.paid} marked paid{pay.data.skipped > 0 && `, ${pay.data.skipped} were not pending`}.</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
      {list.isLoading && <SkeletonRows rows={3} />}
      {list.data?.length === 0 && <p className="mt-3 text-sm text-muted">No commissions here.</p>}
      {!!list.data?.length && (
        <div className="mt-3 overflow-x-auto">
          <table className="w-full min-w-[44rem] text-sm">
            <thead className="text-left text-label text-muted">
              <tr>
                {info.canManage && <th className={th}><span className="sr-only">Pick</span></th>}
                <th className={th}>Order</th><th className={th}>Rep</th><th className={th}>Goods</th><th className={th}>Commission</th><th className={th}>Status</th>
              </tr>
            </thead>
            <tbody>
              {list.data.map(c => (
                <tr key={c.id} className="border-t border-line">
                  {info.canManage && (
                    <td className={td}>
                      {c.status === 'Pending' && <input type="checkbox" aria-label={`Pick ${c.order}`} checked={picked.includes(c.id)} onChange={() => toggle(c.id)} />}
                    </td>
                  )}
                  <td className={td}>{c.order}<span className="block text-label text-muted">{c.customer ?? '—'} · {formatDateTime(c.placedAt)}</span></td>
                  <td className={td}>{c.rep}<span className="block text-label text-muted">{c.via}</span></td>
                  <td className={td}>{money(c.basis, c.currency)}</td>
                  <td className={td}>{money(c.amount, c.currency)}<span className="block text-label text-muted">{c.percent}%</span></td>
                  <td className={td}>
                    <Chip tone={commissionTone(c.status)}>{c.status}</Chip>
                    {c.paidAt && <span className="block text-label text-muted">{formatDateTime(c.paidAt)}{c.paidBy && ` · ${c.paidBy}`}</span>}
                    {c.note && <span className="block text-label text-warn">{c.note}</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  )
}
