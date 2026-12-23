import { useId, useRef, useState, type ChangeEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, apiDelete, apiPost, type ApiError } from '../lib/api'
import {
  agentsPath, type AddResult, type AgentsStatus, type DocumentText, type KnowledgeAnswer, type KnowledgeDocument,
} from '../lib/agents'
import { formatDate } from '../lib/format'
import { Button, Card, Chip, EmptyState, ErrorNote, SkeletonRows, fieldClass } from './ui'

const th = 'px-3 py-2 font-medium'
const td = 'px-3 py-2 align-top'
const MAX_TEXT = 60_000

/** Day 25: the workspace's own documents, and answers that name the passage they came from. */
export function KnowledgeBase({ slug, status }: { slug: string; status: AgentsStatus }) {
  if (!status.knowledge)
    return (
      <Card title="Knowledge base">
        <p className="text-sm text-muted">No database is connected to the agents service yet (DATABASE_URL).</p>
      </Card>
    )
  return (
    <div className="space-y-4">
      {status.canAsk && <Ask slug={slug} />}
      <Documents slug={slug} status={status} />
      {status.canManage && <AddDocument slug={slug} />}
    </div>
  )
}

const docsKey = (slug: string) => ['agents', slug, 'documents']

function Ask({ slug }: { slug: string }) {
  const [question, setQuestion] = useState('')
  const field = useId()
  const ask = useMutation({ mutationFn: (q: string) => apiPost<KnowledgeAnswer>(agentsPath(slug, '/ask'), { question: q }) })
  const r = ask.data
  return (
    <Card title="Ask the documents">
      <form className="flex flex-wrap items-end gap-2" onSubmit={e => { e.preventDefault(); ask.mutate(question.trim()) }}>
        <div className="min-w-0 flex-1 basis-72">
          <label htmlFor={field} className="mb-1 block text-label font-medium">Question</label>
          <input id={field} className={fieldClass} dir="auto" maxLength={500} value={question} placeholder="How much notice do you need for a viewing?"
            onChange={e => setQuestion(e.target.value)} />
        </div>
        <Button disabled={ask.isPending || question.trim().length < 3}>{ask.isPending ? 'Looking…' : 'Ask'}</Button>
      </form>
      <p className="mt-2 text-label text-muted">Answers come from this workspace's documents only. Emails and phone numbers in a question are masked before it goes to the AI.</p>
      {ask.error && <div className="mt-3"><ErrorNote message={(ask.error as ApiError).message} details={(ask.error as ApiError).details} /></div>}
      {r && !ask.isPending && (
        <section aria-label="Answer" className="mt-3 space-y-3 rounded-lg bg-sunken p-3 text-sm">
          {r.answer && <p dir="auto" className="font-medium">{r.answer}</p>}
          {r.note && <p>{r.note}</p>}
          {r.sources.map(s => (
            <blockquote key={s.documentId + s.heading + s.text.slice(0, 40)} className="border-l-2 border-line pl-3">
              <p dir="auto" className="text-label font-medium text-muted">{s.title}{s.heading && ` › ${s.heading}`}</p>
              <p dir="auto" className="mt-1 whitespace-pre-line">{s.text}</p>
            </blockquote>
          ))}
          <p className="text-label text-muted">
            Searched by {r.search}
            {r.inputTokens > 0 && ` · ${r.inputTokens} tokens in, ${r.outputTokens} out · about $${r.costUsd.toFixed(6)}`}
          </p>
        </section>
      )}
    </Card>
  )
}

function Documents({ slug, status }: { slug: string; status: AgentsStatus }) {
  const qc = useQueryClient()
  const [open, setOpen] = useState<string | null>(null)
  const [removing, setRemoving] = useState<string | null>(null)
  const docs = useQuery({ queryKey: docsKey(slug), queryFn: () => api<KnowledgeDocument[]>(agentsPath(slug, '/documents')) })
  const refresh = () => qc.invalidateQueries({ queryKey: docsKey(slug) })
  const samples = useMutation({ mutationFn: () => apiPost<AddResult>(agentsPath(slug, '/documents/samples')), onSettled: refresh })
  const index = useMutation({ mutationFn: () => apiPost<{ indexed: number }>(agentsPath(slug, '/documents/index')), onSettled: refresh })
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(agentsPath(slug, `/documents/${id}`)),
    onSettled: () => { setRemoving(null); return refresh() },
  })
  const error = (docs.error ?? samples.error ?? index.error ?? remove.error) as ApiError | null
  const canIndex = status.canManage && status.ai.provider === 'Gemini' && docs.data?.some(d => !d.byMeaning)

  return (
    <Card title="Documents">
      {status.canManage && (
        <div className="mb-3 flex flex-wrap gap-2">
          <Button variant="quiet" disabled={samples.isPending} onClick={() => samples.mutate()}>{samples.isPending ? 'Adding…' : 'Add demo documents'}</Button>
          {canIndex && (
            <Button variant="quiet" disabled={index.isPending} onClick={() => index.mutate()}>{index.isPending ? 'Working…' : 'Make searchable by meaning'}</Button>
          )}
        </div>
      )}
      {samples.data && !samples.isPending && (
        <p className="mb-3 text-label" role="status">
          {samples.data.added === 0 ? 'The demo documents are already here.' : `${samples.data.added} added.`} {samples.data.note}
        </p>
      )}
      {error && <div className="mb-3"><ErrorNote message={error.message} /></div>}
      {docs.isLoading && <SkeletonRows rows={3} />}
      {docs.data?.length === 0 && (
        <EmptyState title="No documents yet" hint={status.canManage ? 'Add your own below, or start with the demo documents.' : 'A workspace manager can add them.'} />
      )}
      {!!docs.data?.length && (
        <div className="overflow-x-auto">
          <table className="w-full min-w-[34rem] text-left text-sm">
            <thead className="text-label text-muted"><tr>
              <th className={th}>Title</th><th className={th}>Passages</th><th className={th}>Found by</th><th className={th}>Added</th>
              {status.canManage && <th className={th}><span className="sr-only">Actions</span></th>}
            </tr></thead>
            <tbody>
              {docs.data.map(d => (
                <tr key={d.id} className="border-t border-line">
                  <td className={td}>
                    <button dir="auto" className="text-left font-medium text-brand hover:underline" aria-expanded={open === d.id}
                      onClick={() => setOpen(open === d.id ? null : d.id)}>{d.title}</button>
                  </td>
                  <td className={td}>{d.passages}</td>
                  <td className={td}><Chip tone={d.byMeaning ? 'ok' : 'neutral'}>{d.byMeaning ? 'Meaning and words' : 'Words only'}</Chip></td>
                  <td className={td}>{formatDate(d.addedAt)}<span className="block text-label text-muted">{d.addedBy}</span></td>
                  {status.canManage && (
                    <td className={`${td} text-right`}>
                      {removing === d.id ? (
                        <span className="inline-flex gap-3">
                          <button className="font-medium text-bad hover:underline" disabled={remove.isPending} onClick={() => remove.mutate(d.id)}>
                            {remove.isPending ? 'Deleting…' : 'Yes, delete'}
                          </button>
                          <button className="text-muted hover:underline" onClick={() => setRemoving(null)}>Keep</button>
                        </span>
                      ) : (
                        <button className="text-muted hover:underline" aria-label={`Delete ${d.title}`} onClick={() => setRemoving(d.id)}>Delete</button>
                      )}
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {open && <ReadDocument key={open} slug={slug} id={open} />}
    </Card>
  )
}

function ReadDocument({ slug, id }: { slug: string; id: string }) {
  const doc = useQuery({ queryKey: [...docsKey(slug), id], queryFn: () => api<DocumentText>(agentsPath(slug, `/documents/${id}`)), retry: false })
  if (doc.isLoading) return <div className="mt-3"><SkeletonRows rows={2} /></div>
  if (!doc.data) return null
  return <pre dir="auto" className="mt-3 max-h-96 overflow-auto whitespace-pre-wrap rounded-lg bg-sunken p-3 font-sans text-sm">{doc.data.body}</pre>
}

function AddDocument({ slug }: { slug: string }) {
  const qc = useQueryClient()
  const [title, setTitle] = useState('')
  const [text, setText] = useState('')
  const [fileError, setFileError] = useState<string | null>(null)
  const picker = useRef<HTMLInputElement>(null)
  const ids = useId()
  const add = useMutation({
    mutationFn: () => apiPost<AddResult>(agentsPath(slug, '/documents'), { title: title.trim(), text }),
    onSuccess: () => { setTitle(''); setText(''); return qc.invalidateQueries({ queryKey: docsKey(slug) }) },
  })
  const pick = async (e: ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0]
    e.target.value = ''   // so the same file can be chosen again
    if (!file) return
    if (file.size > MAX_TEXT * 4) { setFileError('That file is too long. The limit is 60,000 characters.'); return }
    setFileError(null)
    setText(await file.text())
    if (!title.trim()) setTitle(file.name.replace(/\.(md|txt)$/i, '').replace(/[-_]+/g, ' '))
  }
  const error = add.error as ApiError | null
  return (
    <Card title="Add a document">
      <form className="space-y-3" onSubmit={e => { e.preventDefault(); add.mutate() }}>
        <div>
          <label htmlFor={`${ids}t`} className="mb-1 block text-label font-medium">Title</label>
          <input id={`${ids}t`} className={fieldClass} dir="auto" maxLength={120} value={title} onChange={e => setTitle(e.target.value)} />
        </div>
        <div>
          <label htmlFor={`${ids}b`} className="mb-1 block text-label font-medium">Text</label>
          <textarea id={`${ids}b`} className={`${fieldClass} min-h-40`} dir="auto" value={text} onChange={e => setText(e.target.value)}
            placeholder={'## Section heading\nOne or more paragraphs…'} />
          <p className={`mt-1 text-label ${text.length > MAX_TEXT ? 'text-bad' : 'text-muted'}`}>
            {text.length.toLocaleString()} / {MAX_TEXT.toLocaleString()} characters. Lines starting with ## become sections, and answers name them.
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button disabled={add.isPending || title.trim().length < 2 || text.trim().length < 20 || text.length > MAX_TEXT}>
            {add.isPending ? 'Adding…' : 'Add document'}
          </Button>
          <Button type="button" variant="quiet" onClick={() => picker.current?.click()}>Open a .txt or .md file</Button>
          <input ref={picker} type="file" accept=".txt,.md,text/plain,text/markdown" className="hidden" aria-label="Document file" onChange={pick} />
        </div>
        {fileError && <ErrorNote message={fileError} />}
        {error && <ErrorNote message={error.message} details={error.details} />}
        {add.data && !add.isPending && <p className="text-label" role="status">Added. {add.data.note}</p>}
      </form>
    </Card>
  )
}
