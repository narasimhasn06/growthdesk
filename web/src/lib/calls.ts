// Day 12: missed-call text-back.

export type CallSettings = {
  enabled: boolean; forwardTo: string; text: string; defaultText: string; number: string | null
  missedLast7Days: number; textedBackLast7Days: number; answeredLast7Days: number
}

export type CallRow = {
  id: string; outcome: 'Answered' | 'Missed'; reason: string | null; durationSeconds: number | null
  at: string; textBack: string | null; from: string
  agent: string | null   // Day 13: "Voice agent" when the AI receptionist took the call
}

export type CallResult = { outcome: string; reason: string; callId: string | null; contactId: string | null; textBack: string | null }

/** 95 → "1 min 35 s" */
export function callLength(seconds: number | null) {
  if (seconds == null) return ''
  return seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min${seconds % 60 ? ` ${seconds % 60} s` : ''}`
}
