import { useState } from 'react'
import { formatDate } from '../../lib/format'
import { monthly, usd, type Estimate, type PackView, type Price } from '../../lib/packs'
import { Card, Chip, fieldClass } from '../ui'

/** The monthly cost, line by line, and where each price comes from. */
export function PackCosts({ v }: { v: PackView }) {
  const [picked, setPicked] = useState<string | null>(null)
  const s = v.stacks.find(x => x.key === (picked ?? v.choice?.stack ?? v.recommended)) ?? v.stacks[0]
  const budget = v.answers.budget
  return (
    <div className="space-y-5">
      {v.priceBook.stale && <p className="rounded-lg bg-warn-soft px-4 py-3 text-sm text-warn">The oldest price was read on {formatDate(v.priceBook.oldest)}. Check the price pages before you quote this.</p>}
      <Card title="Each stack in a normal month">
        <ul aria-label="Monthly costs" className="divide-y divide-line text-sm">
          {v.stacks.map(x => <li key={x.key} className="flex flex-wrap justify-between gap-x-4 py-2"><span className="font-medium">{x.name}</span><span>{monthly(x.cost)}</span></li>)}
        </ul>
        <p className="mt-2 text-label text-muted">“From” means that a part has no known price, so it costs more than this.{budget && ` The client has ${usd(Number(budget))} a month in mind.`}</p>
      </Card>
      <Card title="Line by line">
        <select aria-label="Stack" className={`${fieldClass} mb-3 max-w-xs`} value={s.key} onChange={e => setPicked(e.target.value)}>{v.stacks.map(x => <option key={x.key} value={x.key}>{x.name}</option>)}</select>
        <CostLines e={s.cost} />
        <OneOff v={v} />
      </Card>
      <Card title="Where the prices come from">
        <Sources prices={v.priceBook.prices.filter(p => s.cost.lines.some(l => l.prices.includes(p.key)))} />
      </Card>
    </div>
  )
}

export function CostLines({ e }: { e: Estimate }) {
  if (e.lines.length === 0) return <p className="text-sm text-muted">Nothing to pay for with these answers.</p>
  return (
    <table className="w-full text-left text-sm">
      <thead className="sr-only"><tr><th>What</th><th>US dollars a month</th></tr></thead>
      <tbody className="divide-y divide-line">
        {e.lines.map(l => (
          <tr key={l.what} className="break-inside-avoid align-top">
            <td className="py-2 pr-4"><span className="font-medium">{l.what}</span><span className="block text-label text-muted">{l.how}</span></td>
            <td className="py-2 text-right whitespace-nowrap">{l.usd === null ? <span className="text-warn">not known</span> : usd(l.usd)}</td>
          </tr>
        ))}
        <tr className="font-semibold"><td className="py-2 pr-4">Together{e.atLeast && ', without the parts that have no price'}</td><td className="py-2 text-right whitespace-nowrap">{e.atLeast && 'from '}{usd(e.total)}</td></tr>
      </tbody>
    </table>
  )
}

export function OneOff({ v }: { v: PackView }) {
  return v.hours !== null && v.hourUsd !== null
    ? <p className="mt-3 text-sm">Building it, once: {v.hours} hours × {usd(v.hourUsd)} = <strong>{usd(v.hours * v.hourUsd)}</strong></p> : null
}

/** forClient: the report says where a price was read, without the notes meant for the consultant. */
export function Sources({ prices, forClient = false }: { prices: Price[]; forClient?: boolean }) {
  if (prices.length === 0) return <p className="text-sm text-muted">These lines need no price from a price page.</p>
  return (
    <ul aria-label="Prices" className="divide-y divide-line text-sm">
      {prices.map(p => (
        <li key={p.key} className="break-inside-avoid space-y-0.5 py-2 first:pt-0 last:pb-0">
          <p className="flex flex-wrap items-center gap-x-2"><span className="font-medium">{p.tool}</span><span>{p.what}: {usd(p.usd)} {p.unit}</span>{!forClient && !p.firstHand && <Chip tone="warn">Second-hand</Chip>}</p>
          <p className="text-label text-muted">Read on {formatDate(p.readOn)}: <a href={p.source} target="_blank" rel="noreferrer" className="break-all underline">{p.source.replace('https://', '')}</a></p>
          {forClient ? !p.firstHand && <p className="text-label text-muted">As reported there; the provider's own price list decides.</p> : p.note && <p className="text-label text-muted">{p.note}</p>}
        </li>
      ))}
    </ul>
  )
}
