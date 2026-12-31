// Day 37: client packs. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/ClientPackEndpoints.cs and ClientPacks/.
import type { Tone } from './format'

export type PackRow = {
  id: string; client: string; answered: number; questions: number; stack: string | null; done: number; items: number; sample: boolean; updatedAt: string; updatedBy: string
}
export type Question = { key: string; kind: 'text' | 'number' | 'choice' | 'many'; text: string; why: string; options: { key: string; label: string }[] }
export type QuestionGroup = { title: string; questions: Question[] }
export type CostLine = { what: string; usd: number | null; how: string; prices: string[] }
export type Estimate = { lines: CostLine[]; total: number; atLeast: boolean }
export type StackPoint = { kind: 'for' | 'against' | 'blocks'; text: string; question: string | null }
export type Verdict = 'Fits' | 'Limits' | 'No'
export type StackView = { key: string; name: string; verdict: Verdict; points: StackPoint[]; cost: Estimate }
export type Price = { key: string; tool: string; what: string; usd: number; unit: string; source: string; readOn: string; firstHand: boolean; note: string | null }
export type ItemState = 'Open' | 'Done' | 'NotNeeded'
export type PackItem = { key: string; group: string; text: string; proof: string; state: ItemState; note: string; by: string | null; at: string | null }
export type Answers = Record<string, string>
export type PackView = {
  pack: PackRow; version: number; answers: Answers; hours: number | null; hourUsd: number | null; groups: QuestionGroup[]
  missing: string[]; stacks: StackView[]; recommended: string | null
  choice: { stack: string; name: string; why: string; by: string; at: string } | null
  checklist: PackItem[]; priceBook: { prices: Price[]; oldest: string; stale: boolean }
}

export const packsKey = (slug: string) => ['client-packs', slug]
export const packKey = (slug: string, id: string) => ['client-packs', slug, id]

export const verdictLabel: Record<Verdict, string> = { Fits: 'Fits', Limits: 'Fits with limits', No: 'Ruled out' }
export const verdictTone: Record<Verdict, Tone> = { Fits: 'ok', Limits: 'warn', No: 'bad' }
export const pointLabel = { for: 'For', against: 'Against', blocks: 'Rules it out' } as const
export const pointTone = { for: 'ok', against: 'warn', blocks: 'bad' } as const

/** Two decimals, or up to four for a price such as $0.0083. */
export const usd = (n: number) => n.toLocaleString('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: Math.abs(n - Number(n.toFixed(2))) > 1e-9 ? 4 : 2 })
export const monthly = (e: Estimate) => `${e.atLeast ? 'from ' : ''}${usd(e.total)} a month`

export const allQuestions = (v: PackView) => v.groups.flatMap(g => g.questions)
export const answerLabel = (q: Question, value: string) =>
  q.options.length === 0 ? value : value.split(',').map(k => q.options.find(o => o.key === k)?.label ?? k).join(', ')
export const groupBy = (items: PackItem[]) => [...new Set(items.map(i => i.group))].map(g => [g, items.filter(i => i.group === g)] as const)
