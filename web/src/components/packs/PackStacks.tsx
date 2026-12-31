import { useState, type FormEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiPost, type ApiError } from '../../lib/api'
import { ws, type WorkspaceInfo } from '../../lib/crm'
import { formatDateTime } from '../../lib/format'
import { allQuestions, monthly, packKey, packsKey, pointLabel, pointTone, verdictLabel, verdictTone, type PackView, type StackView } from '../../lib/packs'
import { Field } from '../WorkspaceGate'
import { Button, Card, Chip, ErrorNote, fieldClass } from '../ui'

/** Which stack fits. Fixed rules give the reasons; a person chooses. */
export function PackStacks({ v, info }: { v: PackView; info: WorkspaceInfo }) {
  const questions = allQuestions(v)
  const best = v.stacks.find(s => s.key === v.recommended)
  return (
    <div className="space-y-5">
      {v.missing.length > 0 ? (
        <div className="rounded-lg bg-warn-soft px-4 py-3 text-sm text-warn">
          <p className="font-medium">No recommendation yet. These answers are missing:</p>
          <ul className="mt-1 list-disc pl-5">{v.missing.map(k => <li key={k}>{questions.find(q => q.key === k)?.text}</li>)}</ul>
        </div>
      ) : best ? <p className="rounded-lg bg-info-soft px-4 py-3 text-sm text-info">By the rules, <strong>{best.name}</strong> fits best. The order follows the reasons first, then the cost. You decide.</p>
        : <p className="rounded-lg bg-bad-soft px-4 py-3 text-sm text-bad">Every stack is ruled out by an answer. Talk to the client about that one.</p>}
      {v.choice && <Card title="Your choice"><p className="font-medium">{v.choice.name}</p><p className="text-sm break-words">{v.choice.why}</p><p className="mt-1 text-label text-muted">{v.choice.by}, {formatDateTime(v.choice.at)}</p></Card>}
      <ol aria-label="Stacks" className="grid gap-4 lg:grid-cols-2">{v.stacks.map(s => <Stack key={s.key} s={s} v={v} info={info} />)}</ol>
      <p className="text-label text-muted">What is said about GoHighLevel comes from its public price and help pages. Nobody has tried it out for this comparison.</p>
    </div>
  )
}

function Stack({ s, v, info }: { s: StackView; v: PackView; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [asking, setAsking] = useState(false)
  const [why, setWhy] = useState('')
  const choose = useMutation({
    mutationFn: () => apiPost<PackView>(ws(info.slug, `/client-packs/${v.pack.id}/choice`), { version: v.version, stack: s.key, why }),
    onSuccess: next => { setAsking(false); setWhy(''); qc.setQueryData(packKey(info.slug, v.pack.id), next); void qc.invalidateQueries({ queryKey: packsKey(info.slug), exact: true }) },
  })
  const chosen = v.choice?.stack === s.key
  return (
    <li className={`space-y-3 rounded-card border bg-surface p-4 text-sm shadow-sm ${chosen ? 'border-brand' : 'border-line'}`}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="text-base font-semibold">{s.name}</h2>
        <Chip tone={verdictTone[s.verdict]}>{verdictLabel[s.verdict]}</Chip>
        {v.recommended === s.key && <Chip tone="info">Fits best</Chip>}
        {chosen && <Chip tone="info">Chosen</Chip>}
      </div>
      <p className="text-muted">{monthly(s.cost)}</p>
      <ul className="space-y-2">
        {s.points.map(p => <li key={p.text} className="flex items-start gap-2"><span className="shrink-0"><Chip tone={pointTone[p.kind]}>{pointLabel[p.kind]}</Chip></span><span className="min-w-0 break-words">{p.text}</span></li>)}
      </ul>
      {info.canEdit && !chosen && !asking && <Button variant="quiet" aria-label={`Choose ${s.name}`} onClick={() => setAsking(true)}>Choose this one</Button>}
      {asking && (
        <form className="space-y-2 rounded-lg bg-sunken p-3" onSubmit={(e: FormEvent) => { e.preventDefault(); choose.mutate() }}>
          <Field label="Why this one?" hint="The reason stands in the client's report."><input className={fieldClass} value={why} minLength={3} maxLength={300} required autoFocus onChange={e => setWhy(e.target.value)} /></Field>
          {choose.error && <ErrorNote message={choose.error.message} details={(choose.error as ApiError).details} />}
          <div className="flex gap-2"><Button type="submit" disabled={choose.isPending}>Choose</Button><Button type="button" variant="quiet" onClick={() => setAsking(false)}>Cancel</Button></div>
        </form>
      )}
    </li>
  )
}
