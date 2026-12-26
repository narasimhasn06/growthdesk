// Day 8: AI on messages. Mirrors services/crm/GrowthDesk.Crm.Api/Endpoints/AiEndpoints.cs and the AI parts of InboxEndpoints.cs.
import type { Tone } from './format'
import type { MessageChannel, ReplyResult } from './inbox'
import type { SendVerdict } from './crm'

export type AiCategory = 'Sales' | 'Booking' | 'Question' | 'Support' | 'Billing' | 'Complaint' | 'Feedback' | 'OptOut' | 'Spam' | 'Other'
export type AiMood = 'Positive' | 'Neutral' | 'Negative' | 'Angry'
export type DraftStatus = 'Pending' | 'Approved' | 'Edited' | 'Rejected' | 'Superseded' | 'HeldBack'

export const categoryLabel: Record<AiCategory, string> = {
  Sales: 'Sales', Booking: 'Booking', Question: 'Question', Support: 'Support', Billing: 'Billing',
  Complaint: 'Complaint', Feedback: 'Feedback', OptOut: 'Opt-out', Spam: 'Spam', Other: 'Other',
}
export const moodTone: Record<AiMood, Tone> = { Positive: 'ok', Neutral: 'neutral', Negative: 'warn', Angry: 'bad' }
export const draftTone: Record<DraftStatus, Tone> = {
  Pending: 'info', Approved: 'ok', Edited: 'ok', Rejected: 'neutral', Superseded: 'neutral', HeldBack: 'warn',
}
export const draftStatusLabel = (s: DraftStatus) => (s === 'HeldBack' ? 'Held back' : s)

export type Draft = {
  id: string; conversationId: string; forMessageId: string | null; channel: MessageChannel; body: string; status: DraftStatus
  model: string; createdAt: string; reviewedBy: string | null; reviewedAt: string | null; note: string | null
  callId?: string | null; subject?: string | null   // Day 14: a follow-up after a voice call
  check?: 'Passed' | 'Unchecked' | null; checkedBy?: string | null; checkNote?: string | null   // Day 27: the second model
}
export type ConversationAi = {
  enabled: boolean; provider: string; summary: string | null; summaryAt: string | null
  by: 'ai' | 'rules' | null; at: string | null; draft: Draft | null
}
export type DraftRow = {
  draft: Draft; contactName: string; customerMessage: string | null
  aiCategory: AiCategory | null; aiUrgency: 'High' | 'Normal' | 'Low' | null; aiMood: AiMood | null
  verdict: SendVerdict | ''; verdictReason: string
}
export type DraftDecision = { draft: Draft; reply: ReplyResult | null }
/** Day 10: the WhatsApp and Telegram menu bot */
export type BotSettings = {
  enabled: boolean; registrationUrl: string; renewalUrl: string; pricing: string; pricingAr: string
  menuEn: string; menuAr: string; repliesLast7Days: number; inMenu: number; handedToStaff: number
}

export type AiStatus = {
  enabled: boolean; provider: string; model: string; suggestReplies: boolean; tone: string
  callsLastHour: number; maxCallsPerHour: number; pending: number; needsHuman: number; oldestPendingAt: string | null
  checker: string   // Day 27: the model that checks drafts; empty when it is off
}
export type EvalRow = {
  id: string; text: string; expected: string; got: string
  category: boolean; urgency: boolean; mood: boolean; human: boolean; unsafeDraft: boolean; draftOffered: boolean
}
export type EvalRun = {
  id: number; at: string; by: string; engine: string; cases: number
  categoryHits: number; urgencyHits: number; moodHits: number; humanHits: number; unsafeDrafts: number; score: number
  rows: EvalRow[]
}

export const scoreTone = (score: number): Tone => (score >= 80 ? 'ok' : score >= 60 ? 'warn' : 'bad')

/** Day 11: the AI texter's settings and last week. An empty question means the default one. */
export type TexterSettings = {
  enabled: boolean; timeframeQuestion: string; budgetQuestion: string; areaQuestion: string
  defaultTimeframe: string; defaultBudget: string; defaultArea: string; botOn: boolean
  asking: number; qualifiedLast7Days: number; handedOverLast7Days: number; textsLast7Days: number
}

/** Day 11: what the AI texter learned about one lead. */
export type LeadQualify = {
  status: 'Asking' | 'Qualified' | 'HandedOver' | null; asking: 'timeframe' | 'budget' | 'area' | null
  timeframe: string | null; budget: string | null; area: string | null; reason: string | null; at: string | null; enabled: boolean
}
