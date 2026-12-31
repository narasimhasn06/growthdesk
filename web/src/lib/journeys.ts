// Day 9: journeys and the dashboard.
import type { Tone } from './format'

export type JourneyTrigger = 'LeadCreated' | 'StageEntered' | 'Birthday'
export type JourneyAction = 'Message' | 'NotifyTeam'
export type JourneyChannel = 'Best' | 'Email' | 'Sms' | 'WhatsApp'

export type JourneyStep = {
  delayMinutes: number; action: JourneyAction; channel: JourneyChannel; subject: string | null; body: string
  whatsAppTemplate: string | null; templateLanguage: string | null; templateParams: string | null
}
export type JourneyStats = { active: number; completed: number; stopped: number; messages: number; blocked: number }
export type Journey = {
  id: string; key: string; name: string; description: string; trigger: JourneyTrigger; pipelineId: string | null
  stageId: string | null; stageName: string | null; tagFilter: string | null; stopOnReply: boolean; stopOnStageChange: boolean
  skipImported: boolean; active: boolean; activeSince: string; steps: JourneyStep[]; stats: JourneyStats
  pausedAt?: string | null   // Day 36: held in the War room
}
export type JourneyBody = Omit<Journey, 'id' | 'key' | 'stageName' | 'activeSince' | 'stats' | 'pausedAt'>
export type JourneySettings = { reviewUrl: string; n8nReady: boolean; placeholders: Record<string, string>; alertsPlatform?: string | null }
export type JourneyEventRow = {
  id: number; at: string; journeyId: string; journey: string; contactId: string; contactName: string; step: number; outcome: string; detail: string
}
export type EnrollmentRow = {
  id: string; journeyId: string; journey: string; status: 'Active' | 'Completed' | 'Stopped'; nextStep: number; steps: number
  nextAt: string | null; startedAt: string; endedAt: string | null; endReason: string | null
}
export type JourneyRunResult = { enrolled: number; stepsRun: number; stopped: number; completed: number }

export const triggerLabel: Record<JourneyTrigger, string> = {
  LeadCreated: 'New lead', StageEntered: 'Lead enters a stage', Birthday: 'Birthday',
}
export const channelLabel: Record<JourneyChannel, string> = { Best: 'Best channel', Email: 'Email', Sms: 'SMS', WhatsApp: 'WhatsApp' }
export const outcomeTone: Record<string, Tone> = {
  Queued: 'ok', Notified: 'ok', Deferred: 'warn', Skipped: 'neutral', Blocked: 'bad', Failed: 'bad', Stopped: 'neutral',
}
export const enrollmentTone = { Active: 'info', Completed: 'ok', Stopped: 'neutral' } as const

/** "Straight away", "After 2 hours", "After 3 days" (the same words as the API's JourneyRules.DelayLabel). */
export function delayLabel(m: number) {
  if (m === 0) return 'Straight away'
  if (m < 60) return `After ${m} minute${m === 1 ? '' : 's'}`
  if (m < 1440 && m % 60 === 0) return `After ${m / 60} hour${m === 60 ? '' : 's'}`
  if (m % 1440 === 0) return `After ${m / 1440} day${m === 1440 ? '' : 's'}`
  return `After ${m} minutes`
}

export const delayUnits = [
  { label: 'minutes', minutes: 1 }, { label: 'hours', minutes: 60 }, { label: 'days', minutes: 1440 },
] as const

export const newStep = (): JourneyStep => ({
  delayMinutes: 0, action: 'Message', channel: 'Best', subject: null, body: 'Hi {first_name}, ',
  whatsAppTemplate: null, templateLanguage: null, templateParams: null,
})

export const newJourney = (): JourneyBody => ({
  name: '', description: '', trigger: 'StageEntered', pipelineId: null, stageId: null, tagFilter: null,
  stopOnReply: true, stopOnStageChange: true, skipImported: true, active: false, steps: [newStep()],
})

// ---- dashboard ----

export type CountRow = { label: string; count: number }
export type Dashboard = {
  days: number; from: string; currency: string
  leads: { new: number; bySource: CountRow[]; byDay: { date: string; count: number }[]; hot: number; warm: number; cool: number }
  outcomes: { won: number; wonValue: number; lost: number; winRate: number | null }
  speed: { leads: number; measured: number; medianSeconds: number | null; within5Min: number; automatic: number }
  pipelines: { pipelineId: string; pipeline: string; stages: { stageId: string; stage: string; kind: 'Open' | 'Won' | 'Lost'; count: number; value: number }[] }[]
  inbox: { open: number; unread: number; needsHuman: number; pendingDrafts: number; inbound: number; outbound: number }
  journeys: { activeJourneys: number; inProgress: number; queued: number; deferred: number; blocked: number; notified: number }
  /** Day 11: new leads nobody has written to yet (oldest first), and the AI texter's numbers */
  waiting: { leadId: string; title: string; contactName: string; source: string; createdAt: string }[]
  texter: { enabled: boolean; asking: number; qualified: number; handedOver: number }
  /** Day 12: calls to the workspace's number in the period */
  calls: { missed: number; textedBack: number; answered: number }
  /** Day 13: upcoming bookings, and those made (by the voice agent) or cancelled in the period */
  bookings: { upcoming: number; made: number; byVoice: number; cancelled: number }
  /** Day 14: today's call list, top five */
  callList: import('./calls').CallListRow[]
}

/** 42 → "42 s", 150 → "2.5 min", 7200 → "2 h". */
export function duration(seconds: number | null) {
  if (seconds == null) return '—'
  if (seconds < 90) return `${Math.round(seconds)} s`
  if (seconds < 5400) return `${(seconds / 60).toFixed(seconds < 600 ? 1 : 0)} min`
  if (seconds < 172800) return `${(seconds / 3600).toFixed(1).replace(/\.0$/, '')} h`
  return `${Math.round(seconds / 86400)} days`
}

export const pct = (part: number, whole: number) => (whole === 0 ? '—' : `${Math.round((100 * part) / whole)}%`)
