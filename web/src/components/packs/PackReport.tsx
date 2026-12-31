import { useState, type ReactNode } from 'react'
import { formatDate } from '../../lib/format'
import { allQuestions, answerLabel, groupBy, monthly, pointLabel, verdictLabel, type PackView } from '../../lib/packs'
import { Button } from '../ui'
import { CostLines, OneOff, Sources } from './PackCosts'

const Part = ({ title, children }: { title: string; children: ReactNode }) => <section className="space-y-2"><h2 className="break-after-avoid text-lg font-semibold">{title}</h2>{children}</section>

/** The page for the client: printed, or saved as a PDF from the print window. */
export function PackReport({ v }: { v: PackView }) {
  const [today] = useState(() => new Date().toISOString())
  const questions = allQuestions(v)
  const say = (key: string) => { const q = questions.find(x => x.key === key); return q && v.answers[key] ? answerLabel(q, v.answers[key]) : null }
  const s = v.stacks.find(x => x.key === (v.choice?.stack ?? v.recommended))
  const facts = [['What you do', 'business'], ['What should be different', 'goal'], ['How we will see it', 'success'], ['What takes the most time today', 'slow'], ['Where enquiries get lost', 'lost'],
    ['What you need', 'needs'], ['Languages', 'languages'], ['Where the data may be', 'hosting'], ['Sensitive data and rules', 'sensitive'], ['Ready by', 'deadline']].map(([label, key]) => [label, say(key)] as const).filter(([, text]) => text)
  const prices = s ? v.priceBook.prices.filter(p => s.cost.lines.some(l => l.prices.includes(p.key))) : []
  return (
    <div className="space-y-4">
      <div className="no-print flex flex-wrap items-center gap-3">
        <Button onClick={() => window.print()}>Print or save as PDF</Button>
        <p className="text-sm text-muted">{!v.choice ? 'No stack is chosen yet, so the report shows the one that fits best.' : 'In the print window, choose “Save as PDF” to send it.'}</p>
      </div>
      <article aria-label="Report" className="report max-w-3xl space-y-6 rounded-card border border-line bg-surface p-6 text-sm">
        <header><h1 className="text-page font-semibold tracking-tight break-words">{v.pack.client}</h1><p className="text-muted">Proposal for automation, {formatDate(today)}</p></header>
        {facts.length > 0 && <Part title="What we talked about"><dl className="space-y-2">{facts.map(([label, text]) => <div key={label}><dt className="font-medium">{label}</dt><dd className="break-words">{text}</dd></div>)}</dl></Part>}
        {s && (
          <Part title={v.choice ? `Recommendation: ${s.name}` : `Fits best so far: ${s.name}`}>
            {v.choice && <p className="break-words">{v.choice.why}</p>}
            <ul className="list-disc space-y-1 pl-5">{s.points.map(p => <li key={p.text}><strong>{pointLabel[p.kind]}:</strong> {p.text}</li>)}</ul>
            {s.key === 'gohighlevel' && <p className="text-label text-muted">This rests on GoHighLevel's public price and help pages. A 14-day trial comes before the decision.</p>}
          </Part>
        )}
        {s && <Part title={`What it costs: ${monthly(s.cost)}`}><CostLines e={s.cost} /><OneOff v={v} /><p className="text-label text-muted">An estimate from the volumes you gave, in US dollars, without tax. The providers can change their prices.</p></Part>}
        {v.missing.length === 0 && (
          <Part title="What else was compared">
            <table className="w-full text-left"><thead><tr className="border-b border-line"><th className="py-1 pr-3">Stack</th><th className="py-1 pr-3">Result</th><th className="py-1 pr-3">Main reason</th><th className="py-1">A month</th></tr></thead>
              <tbody className="divide-y divide-line">{v.stacks.filter(x => x.key !== s?.key).map(x => (
                <tr key={x.key} className="break-inside-avoid align-top"><td className="py-1 pr-3 font-medium">{x.name}</td><td className="py-1 pr-3">{verdictLabel[x.verdict]}</td>
                  <td className="py-1 pr-3">{(x.points.find(p => p.kind === 'blocks') ?? x.points.find(p => p.kind === 'against'))?.text ?? 'Nothing speaks against it'}</td><td className="py-1">{monthly(x.cost).replace(' a month', '')}</td></tr>
              ))}</tbody></table>
          </Part>
        )}
        <Part title="What you get at the handover">
          {groupBy(v.checklist.filter(i => i.state !== 'NotNeeded')).map(([group, items]) => (
            <div key={group} className="break-inside-avoid"><h3 className="font-medium">{group}</h3><ul className="space-y-1">{items.map(i => <li key={i.key} className="flex gap-2"><span aria-hidden>{i.state === 'Done' ? '☑' : '☐'}</span><span>{i.text}{i.state === 'Done' && <span className="text-muted"> (done {formatDate(i.at)})</span>}</span></li>)}</ul></div>
          ))}
        </Part>
        {prices.length > 0 && <Part title="Where the prices come from"><Sources prices={prices} forClient /></Part>}
      </article>
    </div>
  )
}
