// Day 12: missed-call text-back.

export type CallSettings = {
  enabled: boolean; forwardTo: string; text: string; defaultText: string; number: string | null
  missedLast7Days: number; textedBackLast7Days: number; answeredLast7Days: number
}

export type CallRow = {
  id: string; outcome: 'Answered' | 'Missed'; reason: string | null; durationSeconds: number | null
  at: string; textBack: string | null; from: string
  agent: string | null   // Day 13: "Voice agent" when the AI receptionist took the call
  summary?: string | null; actions?: string[] | null; followUp?: boolean; followedUpAt?: string | null   // Day 14
}

export type CallResult = { outcome: string; reason: string; callId: string | null; contactId: string | null; textBack: string | null }

/** 95 → "1 min 35 s" */
export function callLength(seconds: number | null) {
  if (seconds == null) return ''
  return seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min${seconds % 60 ? ` ${seconds % 60} s` : ''}`
}

// Day 14: call summaries and the morning call list.

export type CallSummaryRow = {
  id: string; contactId: string | null; contactName: string | null; from: string; outcome: 'Answered' | 'Missed'; agent: string | null
  at: string; durationSeconds: number | null; title: string | null; summary: string | null; actions: string[]; interest: string | null
  timeframe: string | null; followUp: boolean; followedUpAt: string | null; followedUpBy: string | null; draftId: string | null
  draftStatus: string | null; draftChannel: string | null; reason: string | null; textBack: string | null; analysedBy: string | null
  aiTokens?: number | null; aiCostUsd?: number | null; analysisNote?: string | null   // Day 15
}
export type CallDetail = { call: CallSummaryRow; transcript: string | null; result: string | null; callerName: string | null; intent: string | null }

export type CallListRow = {
  contactId: string; name: string; phone: string | null; score: number; reasons: string[]; timeframe: string | null
  note: string | null; lastAt: string
}
export type CallListView = {
  enabled: boolean; hour: number; timeZone: string; sentOn: string | null; webhookSecretSet: boolean; rows: CallListRow[]
}
export type CallListSent = { rows: number; telegram: string; email: string; day: string }

/** 85 and up is urgent, 50 and up is today, the rest when there's time. */
export const scoreTone = (n: number) => n >= 85 ? 'bad' as const : n >= 50 ? 'warn' as const : 'info' as const

export const draftLabel = (status: string | null, channel: string | null) =>
  status == null ? null
    : status === 'Pending' ? `Follow-up ${channel === 'Email' ? 'email' : 'text'} waiting for approval`
    : status === 'Approved' || status === 'Edited' ? `Follow-up ${channel === 'Email' ? 'email' : 'text'} sent`
    : `Follow-up ${status === 'HeldBack' ? 'held back' : status.toLowerCase()}`
