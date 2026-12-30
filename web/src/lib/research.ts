// Day 35: website checks and competitors. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/ResearchEndpoints.cs.
import type { Tone } from './format'

export type Weight = 'High' | 'Medium' | 'Low'
export type SeoSite = {
  id: string; address: string; status: 'Waiting' | 'Ready'; demo: boolean; addedBy: string; createdAt: string; checkedAt: string | null; problem: string | null
  high: number; medium: number; low: number
}
export type Finding = { key: string; weight: Weight; page: string; title: string; evidence: string; fix: string; state: '' | 'New' | 'Still there' | 'Aside' }
export type SeoPage = { path: string; status: number; words: number; title: string | null; problem: string | null }
export type PageWords = { page: string; title: string; description: string; problem: string | null; checkedBy: string | null; note: string | null }
export type SeoAudit = {
  at: string; before: string | null; problem: string | null; note: string | null; model: string | null; aiCostUsd: number | null
  pages: SeoPage[]; findings: Finding[]; fixed: Omit<Finding, 'state'>[]; words: PageWords[]
}
export type SeoSiteList = { aiOn: boolean; sites: SeoSite[] }
export type SeoSiteView = { site: SeoSite; audit: SeoAudit | null }

export type Rival = { id: string; name: string; pages: string[]; demo: boolean; addedBy: string }
export type RivalPoint = { rival: string; url: string; kind: 'New' | 'Gone' | 'There'; quote: string; says: string }
export type RivalPage = { rivalId: string; rival: string; url: string; since: string | null; added: string[]; removed: string[]; now: string[]; problem: string | null }
export type RivalReport = {
  week: string; status: 'Waiting' | 'Ready'; by: string; at: string | null; note: string | null; model: string | null; checkedBy: string | null; aiCostUsd: number | null
  points: RivalPoint[]; changes: RivalPage[]
}
export type RivalsView = { aiOn: boolean; weekly: boolean; timeZone: string; thisWeek: string; rivals: Rival[]; weeks: string[]; report: RivalReport | null }

export const maxRivalPages = 3
export const weightTone: Record<Weight, Tone> = { High: 'bad', Medium: 'warn', Low: 'neutral' }
export const kinds: Record<RivalPoint['kind'], { tone: Tone; label: string }> = {
  New: { tone: 'ok', label: 'New' }, Gone: { tone: 'warn', label: 'Gone' }, There: { tone: 'info', label: 'On the page' },
}

/** https://www.shop.com/prices → www.shop.com/prices */
export const shortUrl = (url: string) => url.replace(/^https?:\/\//, '').replace(/\/$/, '')
export const count = (n: number, one: string, many = `${one}s`) => `${n} ${n === 1 ? one : many}`
