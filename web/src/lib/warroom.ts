// Day 36: the war room. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/WarRoomEndpoints.cs and WarRoom/.
import type { Tone } from './format'

export type FailedKind = 'store' | 'payments' | 'access' | 'alerts'
export type FailedRow = {
  kind: FailedKind; id: string; what: string; status: 'Failed' | 'Dead'; reason: string | null; attempts: number; at: string; nextAt: string | null; sample: boolean
}
export type AutomationState = 'Running' | 'Paused' | 'Off'
export type AutomationRow = {
  key: string; name: string; kind: 'Kept' | 'Held' | 'LeftOut'; state: AutomationState; page: string; whilePaused: string; onResume: string
  pausedAt: string | null; pausedBy: string | null; reason: string | null; waiting: number
}
export type IncidentRow = {
  id: string; title: string; status: 'Open' | 'Closed'; failures: number; openedAt: string; openedBy: string; lastAt: string
  closedAt: string | null; closedBy: string | null; cause: string | null; alertNote: string | null
}
export type PauseRow = { name: string; pausedAt: string; pausedBy: string; reason: string; resumedAt: string | null; resumedBy: string | null; outcome: string | null }
export type WarRoomView = { failed: FailedRow[]; automations: AutomationRow[]; incidents: IncidentRow[]; pauses: PauseRow[]; sampleReady: boolean }
export type WarRoomBadge = { open: number; paused: number }
export type IncidentView = {
  incident: IncidentRow
  failures: { kind: string; what: string; at: string; state: '' | 'Failed' | 'Waiting' | 'Solved' }[]
  notes: { at: string; by: string; text: string }[]
}
export type ReplayResult = { done: number; failed: number; message: string }
export type ResumeResult = { automation: AutomationRow; outcome: string }

export const kindLabel: Record<FailedKind, string> = {
  store: 'Shopify → GrowthDesk', payments: 'Razorpay → GrowthDesk', access: 'Access change → course site', alerts: 'Journey alert → automation',
}
export const stateTone: Record<AutomationState, Tone> = { Running: 'ok', Paused: 'warn', Off: 'neutral' }
export const failureTone = { '': 'neutral', Failed: 'bad', Waiting: 'info', Solved: 'ok' } as const

export const warRoomKey = (slug: string) => ['war-room', slug]
export const badgeKey = (slug: string | null) => ['war-room', slug, 'badge']

/** What a pause holds: deliveries in a queue, or people in a journey. */
export const waitingLabel = (a: AutomationRow) => a.waiting === 0 ? 'nothing waits yet' : a.kind === 'Kept'
  ? `${a.waiting} ${a.waiting === 1 ? 'delivery waits' : 'deliveries wait'}` : a.kind === 'Held' ? `${a.waiting} ${a.waiting === 1 ? 'person waits' : 'people wait'}` : ''
