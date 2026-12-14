import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { apiUpload, type ApiError } from '../lib/api'
import { outcomeTone, ws, type ImportResponse, type WorkspaceInfo } from '../lib/crm'
import { formatPhone } from '../lib/format'
import { WorkspaceGate } from '../components/WorkspaceGate'
import { Button, Card, Chip, EmptyState, ErrorNote, LinkButton, PageHeader } from '../components/ui'

export default function ImportPage() {
  return <WorkspaceGate>{info => <Import key={info.slug} info={info} />}</WorkspaceGate>
}

// A Follow Up Boss style export with fictional people (UK drama-range phones), to try the import.
const sampleCsv = [
  'First Name,Last Name,Email 1,Phone 1,Stage,Lead Source,Assigned To,Tags,Background',
  'Lena,Hart,lena.hart@example.com,07700 900170,New enquiry,Follow Up Boss,Cara Seat,"seller, spring",Wants a valuation in March',
  'Marco,Silva,marco.silva@example.net,+44 7700 900171,,Google Sheet,,buyer,',
  'LENA,Hart,LENA.HART@example.com,,,,,vip,Same person in capitals: merges with the first row',
  'Ruth,Ng,,07700 900172,Valuation booked,Follow Up Boss,Ben Agent,seller,',
  'No,Details,,,,,,,This row has no email or phone and is skipped',
].join('\r\n')

const previewTone = { New: 'ok', Merge: 'info', Skip: 'bad' } as const

function Import({ info }: { info: WorkspaceInfo }) {
  const qc = useQueryClient()
  const [file, setFile] = useState<File | null>(null)
  const preview = useMutation({ mutationFn: (f: File) => apiUpload<ImportResponse>(ws(info.slug, '/import/contacts?dryRun=true'), f) })
  const run = useMutation({
    mutationFn: (f: File) => apiUpload<ImportResponse>(ws(info.slug, '/import/contacts?dryRun=false'), f),
    onSuccess: () => {
      for (const k of ['contacts', 'leads', 'tags', 'intake-events', 'audit']) qc.invalidateQueries({ queryKey: [k, info.slug] })
      qc.invalidateQueries({ queryKey: ['workspaces'] })
    },
  })
  const sampleUrl = useMemo(() => URL.createObjectURL(new Blob([sampleCsv], { type: 'text/csv' })), [])

  if (!info.canManage)
    return <EmptyState title="Only a workspace manager can import contacts" action={<LinkButton to="/contacts">Back to contacts</LinkButton>} />

  const choose = (f: File | null) => { setFile(f); preview.reset(); run.reset(); if (f) preview.mutate(f) }
  const p = preview.data
  const counts = p ? { New: 0, Merge: 0, Skip: 0, ...Object.fromEntries(['New', 'Merge', 'Skip'].map(o => [o, p.preview.filter(r => r.outcome === o).length])) } : null
  const error = (preview.error ?? run.error) as ApiError | null
  const done = run.data

  return (
    <section className="max-w-6xl space-y-4">
      <PageHeader title="Import contacts" subtitle={`CSV into ${info.name}: a Follow Up Boss export, a Google Sheet or any spreadsheet`}
        actions={<LinkButton to="/intake">Lead intake</LinkButton>} />
      <Card title="1. Choose a file">
        <p className="mb-3 text-sm text-muted">
          Up to 1,000 rows and 1 MB. Columns are matched by name: First Name, Last Name (or Name), Email, Phone, Company, Tags,
          Stage, Pipeline, Lead Source, Assigned To, Value and Notes; Follow Up Boss names such as Email 1 and Background work too.
          Nothing is saved until you press Import.
        </p>
        <div className="flex flex-wrap items-center gap-3">
          <input type="file" accept=".csv,text/csv" aria-label="CSV file"
            className="text-sm file:mr-3 file:rounded-lg file:border file:border-line file:bg-surface file:px-3 file:py-2 file:text-sm"
            onChange={e => choose(e.target.files?.[0] ?? null)} />
          <a href={sampleUrl} download="growthdesk-sample-import.csv" className="text-sm text-brand hover:underline">Download a sample file</a>
        </div>
      </Card>

      {preview.isPending && <p className="text-sm text-muted">Reading the file…</p>}
      {error && <ErrorNote message={error.message} details={error.details} />}

      {p && !done && (
        <Card title="2. Check the preview">
          <div className="mb-3 flex flex-wrap gap-2 text-sm">
            <Chip tone="ok">{counts!.New} new</Chip><Chip tone="info">{counts!.Merge} merge</Chip><Chip tone="bad">{counts!.Skip} skip</Chip>
          </div>
          <p className="text-label text-muted">Columns used: {p.mappedColumns.join(' · ')}</p>
          {p.ignoredColumns.length > 0 && <p className="text-label text-muted">Ignored: {p.ignoredColumns.join(', ')}</p>}
          <div className="mt-3 max-h-[28rem] overflow-auto">
            <table className="w-full text-sm">
              <thead className="sticky top-0 bg-surface text-left text-label text-muted">
                <tr><th className="py-2 pr-3">Row</th><th className="py-2 pr-3">Name</th><th className="py-2 pr-3">Email</th><th className="py-2 pr-3">Phone</th>
                  <th className="py-2 pr-3">Stage</th><th className="py-2 pr-3">Assigned to</th><th className="py-2 pr-3">Result</th></tr>
              </thead>
              <tbody>
                {p.preview.map(r => (
                  <tr key={r.row} className="border-t border-line align-top">
                    <td className="py-2 pr-3 text-muted">{r.row}</td>
                    <td className="py-2 pr-3 font-medium">{r.name}</td>
                    <td className="py-2 pr-3 text-muted">{r.email ?? '—'}</td>
                    <td className="whitespace-nowrap py-2 pr-3 text-muted">{formatPhone(r.phone)}</td>
                    <td className="py-2 pr-3">{r.stage ?? <span className="text-muted">first stage</span>}</td>
                    <td className="py-2 pr-3">{r.assignTo ?? <span className="text-muted">routing</span>}</td>
                    <td className="py-2 pr-3"><Chip tone={previewTone[r.outcome]}>{r.outcome}</Chip>
                      {r.reason && <span className="block text-label text-muted">{r.reason}</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="mt-4 flex flex-wrap items-center gap-3">
            <Button disabled={!file || run.isPending || counts!.New + counts!.Merge === 0} onClick={() => file && run.mutate(file)}>
              {run.isPending ? 'Importing…' : `Import ${counts!.New + counts!.Merge} rows`}
            </Button>
            <span className="text-label text-muted">Skipped rows are logged as rejected. Each row goes through the same de-duplication and routing as webhooks.</span>
          </div>
        </Card>
      )}

      {done && (
        <Card title="3. Done">
          <div className="mb-3 flex flex-wrap gap-2 text-sm">
            {(['Created', 'Merged', 'Rejected'] as const).map(o => (
              <Chip key={o} tone={outcomeTone[o]}>{done.results.filter(r => r.outcome === o).length} {o.toLowerCase()}</Chip>
            ))}
          </div>
          <ul className="divide-y divide-line text-sm">
            {done.results.map(r => (
              <li key={r.row} className="flex flex-wrap items-center gap-2 py-2">
                <span className="w-12 text-muted">Row {r.row}</span>
                <Chip tone={outcomeTone[r.outcome]}>{r.outcome}</Chip>
                {r.contactId && <Link to={`/contacts/${r.contactId}`} className="text-brand hover:underline">Contact</Link>}
                {r.leadId && <Link to={`/leads/${r.leadId}`} className="text-brand hover:underline">Lead</Link>}
                {r.assignedTo && <span className="text-muted">to {r.assignedTo}</span>}
                {r.reason && <span className="text-label text-muted">{r.reason}</span>}
              </li>
            ))}
          </ul>
          <div className="mt-4 flex gap-2">
            <LinkButton to="/contacts">See contacts</LinkButton>
            <Button variant="quiet" onClick={() => choose(null)}>Import another file</Button>
          </div>
        </Card>
      )}
    </section>
  )
}
