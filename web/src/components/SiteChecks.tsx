import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiAction, apiDelete, apiPost, type ApiError } from '../lib/api'
import { ws, type WorkspaceInfo } from '../lib/crm'
import { formatDate, formatDateTime } from '../lib/format'
import { count, shortUrl, weightTone, type Finding, type PageWords, type SeoAudit, type SeoSite, type SeoSiteList, type SeoSiteView } from '../lib/research'
import { CopyButton } from './CopyButton'
import { Field } from './WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, fieldClass, SkeletonRows } from './ui'

/** Day 35: the websites of a workspace and what the last check of each one found. */
export function SiteChecks({ info }: { info: WorkspaceInfo }) {
  const [open, setOpen] = useState<string | null>(null)
  const [adding, setAdding] = useState(false)
  const q = useQuery({
    queryKey: ['seo-sites', info.slug], queryFn: () => api<SeoSiteList>(ws(info.slug, '/research/sites')),
    refetchInterval: query => query.state.data?.sites.some(s => s.status === 'Waiting') ? 3_000 : 60_000,
  })
  const v = q.data
  if (q.isLoading) return <SkeletonRows rows={4} />
  if (!v) return <ErrorNote message={(q.error as Error | null)?.message ?? 'The websites could not be loaded.'} />
  const shown = v.sites.find(s => s.id === open) ?? v.sites[0]
  return (
    <div className="space-y-5">
      {!v.aiOn && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">AI is off. The check works without it; only the suggested titles and descriptions are missing.</p>}
      {info.canManage && !adding && <Button onClick={() => setAdding(true)}>Add a website</Button>}
      {adding && <AddSite info={info} onClose={() => setAdding(false)} onAdded={id => { setAdding(false); setOpen(id) }} />}
      {v.sites.length === 0 && !adding && <EmptyState title="No websites yet" hint={info.canManage ? 'Add your own website, and GrowthDesk reads up to ten of its pages.' : 'A manager adds the websites.'} />}
      {v.sites.length > 1 && (
        <ul aria-label="Websites" className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
          {v.sites.map(s => (
            <li key={s.id}>
              <button onClick={() => setOpen(s.id)} aria-pressed={s.id === shown?.id}
                className={`h-full w-full space-y-1 rounded-lg border bg-surface p-3 text-left text-sm shadow-sm hover:bg-sunken ${s.id === shown?.id ? 'border-brand' : 'border-line'}`}>
                <span className="block font-medium break-words">{shortUrl(s.address)}</span>
                <span className="block text-label text-muted">
                  {s.status === 'Waiting' ? 'being checked…' : !s.checkedAt ? 'not checked yet' : s.problem ? 'could not be read' : `${s.high} high, ${s.medium} medium, ${s.low} low`}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {shown && <Site key={shown.id} head={shown} info={info} />}
    </div>
  )
}

function AddSite({ info, onClose, onAdded }: { info: WorkspaceInfo; onClose: () => void; onAdded: (id: string) => void }) {
  const qc = useQueryClient()
  const [address, setAddress] = useState('')
  const add = useMutation({
    mutationFn: () => apiPost<SeoSite>(ws(info.slug, '/research/sites'), { address }),
    onSuccess: async s => { await qc.invalidateQueries({ queryKey: ['seo-sites', info.slug] }); onAdded(s.id) },
  })
  const submit = (e: FormEvent) => { e.preventDefault(); add.mutate() }
  return (
    <Card title="Add a website">
      <form className="max-w-prose space-y-3" onSubmit={submit}>
        <Field label="Address" hint="Use a website you are responsible for. GrowthDesk reads up to ten public pages, slowly, and keeps to its robots.txt. Their text goes to the AI.">
          <input className={fieldClass} value={address} maxLength={300} required autoCapitalize="none" autoCorrect="off" onChange={e => setAddress(e.target.value)} placeholder="www.your-business.com" />
        </Field>
        {add.error && <ErrorNote message={add.error.message} details={(add.error as ApiError).details} />}
        <div className="flex gap-2">
          <Button type="submit" disabled={add.isPending}>{add.isPending ? 'Adding…' : 'Add and check'}</Button>
          <Button type="button" variant="quiet" onClick={onClose}>Cancel</Button>
        </div>
      </form>
    </Card>
  )
}

function Site({ head, info }: { head: SeoSite; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const path = ws(info.slug, `/research/sites/${head.id}`)
  const [removing, setRemoving] = useState(false)
  // the time of the check is part of the key: when a new one is there, the list says so and the findings are read again
  const q = useQuery({ queryKey: ['seo-site', info.slug, head.id, head.checkedAt], queryFn: () => api<SeoSiteView>(path), placeholderData: before => before })
  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: ['seo-site', info.slug, head.id] }), qc.invalidateQueries({ queryKey: ['seo-sites', info.slug] })])
  const check = useMutation({ mutationFn: () => apiAction(`${path}/check`), onSettled: refresh })
  const remove = useMutation({ mutationFn: () => apiDelete(path), onSettled: refresh })
  const aside = useMutation({ mutationFn: (b: { key: string; aside: boolean }) => apiAction(`${path}/aside`, b), onSettled: refresh })
  const waiting = head.status === 'Waiting'
  const audit = q.data?.audit
  const error = (check.error ?? remove.error ?? aside.error) as ApiError | null
  if (!q.data) return q.error ? <ErrorNote message={(q.error as Error).message} /> : <SkeletonRows rows={4} />
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-start gap-3">
        <div className="min-w-0 flex-1 basis-64">
          <h2 className="flex flex-wrap items-center gap-2 text-base font-semibold break-all">
            {head.demo ? shortUrl(head.address) : <a href={head.address} target="_blank" rel="noreferrer" className="hover:underline">{shortUrl(head.address)}</a>}
            {head.demo && <Chip tone="info">Invented for the demo</Chip>}
          </h2>
          <p className="text-label text-muted">
            {audit ? `Checked ${formatDateTime(audit.at)}${audit.pages.length ? ` · ${count(audit.pages.length, 'page')} read` : ''}` : 'Not checked yet'}
            {audit?.before && ` · compared with ${formatDate(audit.before)}`}
          </p>
        </div>
        {waiting && <Chip tone="info">Being checked…</Chip>}
        {info.canManage && !waiting && (
          <div className="flex flex-wrap items-center gap-2">
            <Button disabled={check.isPending} onClick={() => check.mutate()}>{audit ? 'Check again' : 'Check it now'}</Button>
            {removing
              ? (
                <>
                  <span className="text-sm">Remove it and its checks?</span>
                  <Button variant="danger" disabled={remove.isPending} onClick={() => remove.mutate()}>Remove</Button>
                  <Button variant="quiet" onClick={() => setRemoving(false)}>Keep it</Button>
                </>
              )
              : <Button variant="quiet" onClick={() => setRemoving(true)}>Remove website</Button>}
          </div>
        )}
      </div>
      {waiting && <p role="status" className="text-sm text-muted">GrowthDesk is reading the pages, one after another. This takes up to a few minutes, and the result shows up here by itself.</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}
      {audit?.problem && <ErrorNote message={`The website could not be read. ${audit.problem}`} />}
      {audit && !audit.problem && <Audit audit={audit} canManage={info.canManage} busy={aside.isPending} onAside={(key, on) => aside.mutate({ key, aside: on })} />}
    </div>
  )
}

function Audit({ audit, canManage, busy, onAside }: { audit: SeoAudit; canManage: boolean; busy: boolean; onAside: (key: string, aside: boolean) => void }) {
  const open = audit.findings.filter(f => f.state !== 'Aside')
  const aside = audit.findings.filter(f => f.state === 'Aside')
  const row = (f: Finding) => <FindingRow key={f.key} f={f} canManage={canManage} busy={busy} onAside={onAside} />
  return (
    <>
      <Card title={open.length === 0 ? 'Findings' : `Findings: ${(['High', 'Medium', 'Low'] as const).map(w => `${open.filter(f => f.weight === w).length} ${w.toLowerCase()}`).join(', ')}`}>
        {open.length === 0 ? <p className="text-sm">Nothing found on the pages that were read.</p> : <ul aria-label="Findings" className="divide-y divide-line">{open.map(row)}</ul>}
      </Card>
      {audit.fixed.length > 0 && (
        <Card title="Fixed since the last check">
          <ul aria-label="Fixed" className="space-y-1 text-sm">{audit.fixed.map(f => <li key={f.key}><span className="text-ok">✓</span> {f.title} <span className="text-muted">on {f.page}</span></li>)}</ul>
        </Card>
      )}
      {audit.note && <p className="rounded-lg bg-warn-soft px-3 py-2 text-sm text-warn">{audit.note}</p>}
      {audit.words.length > 0 && (
        <Card title="Suggested titles and descriptions">
          <p className="mb-3 text-label text-muted">
            Written by {audit.model ?? 'the AI'} from the text of each page{audit.aiCostUsd != null && audit.aiCostUsd > 0 && `, about $${audit.aiCostUsd.toFixed(4)}`}. Read them before you put them on the site.
          </p>
          <ul aria-label="Suggestions" className="grid items-start gap-3 lg:grid-cols-2">{audit.words.map(w => <li key={w.page} className="min-w-0"><Words w={w} /></li>)}</ul>
        </Card>
      )}
      {aside.length > 0 && (
        <details className="rounded-card border border-line bg-surface p-4 text-sm">
          <summary className="cursor-pointer font-medium">Set aside ({aside.length})</summary>
          <ul aria-label="Set aside" className="mt-2 divide-y divide-line">{aside.map(row)}</ul>
        </details>
      )}
      <details className="rounded-card border border-line bg-surface p-4 text-sm">
        <summary className="cursor-pointer font-medium">The pages that were read</summary>
        <ul className="mt-3 space-y-2">
          {audit.pages.map(p => (
            <li key={p.path} className="min-w-0 break-words"><span className="font-medium">{p.path}</span> <span className="text-muted">· {p.problem ?? (p.status === 200 ? count(p.words, 'word') : `answer ${p.status}`)}{p.title && ` · ${p.title}`}</span></li>
          ))}
        </ul>
      </details>
    </>
  )
}

function FindingRow({ f, canManage, busy, onAside }: { f: Finding; canManage: boolean; busy: boolean; onAside: (key: string, aside: boolean) => void }) {
  const aside = f.state === 'Aside'
  return (
    <li className="flex flex-wrap items-start gap-x-3 gap-y-1 py-3 text-sm first:pt-0 last:pb-0">
      <span className="w-20 shrink-0"><Chip tone={weightTone[f.weight]}>{f.weight}</Chip></span>
      <div className="min-w-0 flex-1 basis-64 space-y-1">
        <p className="font-medium">{f.title} <span className="font-normal text-muted">on {f.page}</span>{f.state && !aside && <span className={`ml-2 text-label ${f.state === 'New' ? 'text-info' : 'text-muted'}`}>{f.state}</span>}</p>
        <p className="break-words"><span className="text-muted">Found: </span>{f.evidence}</p>
        <p className="text-muted">{f.fix}</p>
      </div>
      {canManage && <Button variant="quiet" disabled={busy} onClick={() => onAside(f.key, !aside)}>{aside ? 'Take back' : 'Set aside'}</Button>}
    </li>
  )
}

function Words({ w }: { w: PageWords }) {
  return (
    <div className={`space-y-2 rounded-lg border p-3 text-sm ${w.problem ? 'border-bad/40' : 'border-line'}`}>
      <p className="text-label text-muted break-words">{w.page}</p>
      <p className="font-medium text-info break-words">{w.title}</p>
      <p className="break-words">{w.description}</p>
      <p className="text-label text-muted">{w.title.length} and {w.description.length} characters{w.checkedBy && ` · checked by ${w.checkedBy}`}</p>
      {w.note && <p className="text-label text-warn">{w.note}</p>}
      {w.problem
        ? <p className="rounded-lg bg-bad-soft px-2 py-1 text-bad">Don’t use it as it is. {w.problem}</p>
        : <div className="flex flex-wrap gap-2"><CopyButton label="Copy title" text={w.title} /><CopyButton label="Copy description" text={w.description} /></div>}
    </div>
  )
}
