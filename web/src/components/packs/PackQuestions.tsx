import { useEffect, useRef, useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiSend, type ApiError } from '../../lib/api'
import { ws, type WorkspaceInfo } from '../../lib/crm'
import { answerLabel, packKey, packsKey, type Answers, type PackView, type Question } from '../../lib/packs'
import { Field } from '../WorkspaceGate'
import { Button, Card, ErrorNote, fieldClass } from '../ui'

type Draft = { client: string; answers: Answers; hours: string; hourUsd: string }
const toDraft = (v: PackView): Draft => ({ client: v.pack.client, answers: v.answers, hours: v.hours?.toString() ?? '', hourUsd: v.hourUsd?.toString() ?? '' })

/** The questionnaire. It saves by itself a second after the last change, and at once when a field is left. */
export function PackQuestions({ v, info }: { v: PackView; info: WorkspaceInfo }) {
  return info.canEdit ? <Form v={v} info={info} /> : <Answered v={v} />
}

function Form({ v, info }: { v: PackView; info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [draft, setDraft] = useState(() => toDraft(v))
  const [saved, setSaved] = useState(draft)          // what the server has
  const [tried, setTried] = useState(draft)          // the last one sent, so that a refused draft isn't sent again and again
  const save = useMutation({
    mutationFn: (d: Draft) => apiSend<PackView>('PUT', ws(info.slug, `/client-packs/${v.pack.id}`), {
      version: v.version, client: d.client, answers: d.answers, hours: d.hours === '' ? null : Number(d.hours), hourUsd: d.hourUsd === '' ? null : Number(d.hourUsd),
    }),
    onSuccess: (next, d) => { setSaved(d); qc.setQueryData(packKey(info.slug, v.pack.id), next); void qc.invalidateQueries({ queryKey: packsKey(info.slug), exact: true }) },
  })
  const due = draft !== saved && draft !== tried && !save.isPending
  const send = () => { if (due) { setTried(draft); save.mutate(draft) } }
  const latest = useRef(send)
  useEffect(() => { latest.current = send })
  useEffect(() => {
    if (!due) return
    const t = setTimeout(() => latest.current(), 1000)
    return () => clearTimeout(t)
  }, [due, draft])
  useEffect(() => () => latest.current(), [])        // leaving the tab

  const error = save.error as ApiError | null
  const conflict = error?.status === 409
  const set = (key: string, value: string) => setDraft(d => ({ ...d, answers: { ...d.answers, [key]: value } }))
  const reload = async () => {
    await qc.refetchQueries({ queryKey: packKey(info.slug, v.pack.id) })
    const fresh = toDraft(qc.getQueryData<PackView>(packKey(info.slug, v.pack.id))!)
    setDraft(fresh); setSaved(fresh); setTried(fresh); save.reset()
  }
  return (
    <div className="space-y-5" onBlur={send}>
      <p role="status" className="text-sm text-muted">{save.isPending ? 'Saving…' : error ? 'Not saved' : draft === saved ? 'Everything is saved. No passwords, keys or customers’ names in here, please.' : 'Not saved yet…'}</p>
      {error && <div className="space-y-2"><ErrorNote message={error.message} details={error.details} />{conflict && <Button variant="quiet" onClick={() => void reload()}>Load it again (your last change is lost)</Button>}</div>}
      {v.groups.map((g, i) => (
        <Card key={g.title} title={`${i + 1}. ${g.title}`}>
          <div className="grid gap-4 md:grid-cols-2">
            {i === 0 && <Field label="Client" hint="Stands at the top of the report."><input className={fieldClass} value={draft.client} maxLength={120} onChange={e => setDraft(d => ({ ...d, client: e.target.value }))} /></Field>}
            {g.questions.map(q => <Ask key={q.key} q={q} value={draft.answers[q.key] ?? ''} onChange={value => set(q.key, value)} />)}
          </div>
        </Card>
      ))}
      <Card title="Your own work">
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Hours to build it" hint="Your estimate. GrowthDesk doesn't guess it."><input className={fieldClass} type="number" min={0} max={10000} step="any" value={draft.hours} onChange={e => setDraft(d => ({ ...d, hours: e.target.value }))} /></Field>
          <Field label="US dollars an hour" hint="Hours and price stand in the report, once both are filled in."><input className={fieldClass} type="number" min={0} max={10000} step="any" value={draft.hourUsd} onChange={e => setDraft(d => ({ ...d, hourUsd: e.target.value }))} /></Field>
        </div>
      </Card>
    </div>
  )
}

function Ask({ q, value, onChange }: { q: Question; value: string; onChange: (value: string) => void }) {
  if (q.kind === 'many') {
    const chosen = value ? value.split(',') : []
    const toggle = (key: string) => onChange(q.options.map(o => o.key).filter(k => k === key ? !chosen.includes(k) : chosen.includes(k)).join(','))
    return (
      <fieldset className="text-sm md:col-span-2">
        <legend className="mb-1 font-medium">{q.text}</legend>
        <div className="grid gap-x-4 sm:grid-cols-2 lg:grid-cols-3">
          {q.options.map(o => <label key={o.key} className="flex min-h-9 items-center gap-2"><input type="checkbox" className="size-4 accent-brand" checked={chosen.includes(o.key)} onChange={() => toggle(o.key)} />{o.label}</label>)}
        </div>
        <span className="mt-1 block text-label text-muted">{q.why}</span>
      </fieldset>
    )
  }
  return (
    <Field label={q.text} hint={q.why}>
      {q.kind === 'choice' ? (
        <select className={fieldClass} value={value} onChange={e => onChange(e.target.value)}>
          <option value="">Not asked yet</option>
          {q.options.map(o => <option key={o.key} value={o.key}>{o.label}</option>)}
        </select>
      ) : q.kind === 'number'
        ? <input className={fieldClass} inputMode="numeric" value={value} maxLength={8} onChange={e => onChange(e.target.value.replace(/\D/g, ''))} />
        : <textarea className={fieldClass} rows={2} value={value} maxLength={600} onChange={e => onChange(e.target.value)} />}
    </Field>
  )
}

function Answered({ v }: { v: PackView }) {
  return (
    <div className="space-y-5">
      {v.groups.map((g, i) => (
        <Card key={g.title} title={`${i + 1}. ${g.title}`}>
          <dl className="grid gap-4 text-sm md:grid-cols-2">
            {g.questions.map(q => (
              <div key={q.key}><dt className="font-medium">{q.text}</dt><dd className="break-words text-muted">{v.answers[q.key] ? answerLabel(q, v.answers[q.key]) : 'Not asked yet'}</dd></div>
            ))}
          </dl>
        </Card>
      ))}
    </div>
  )
}
