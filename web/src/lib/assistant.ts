// Day 31: the executive assistant. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/AssistantEndpoints.cs.

export type AgendaRow = {
  id: string; kind: 'booking' | 'event'; title: string; startsAt: string; minutes: number; who: string | null; contactId: string | null
  place: string | null; notes: string | null; by: string; canChange: boolean
  reminder: 'waits' | 'sent' | 'failed' | 'nowhere' | 'off'; remindedAt: string | null; reminderNote: string | null
}
export type AssistantSettings = {
  briefingEnabled: boolean; briefingHour: number; remindersEnabled: boolean; reminderMinutes: number; timeZone: string
}
export type BriefingSection = { title: string; path: string; lines: string[] }
export type Briefing = {
  day: string; status: 'Sending' | 'Sent' | 'Failed' | 'Nowhere'; attempts: number; claimedAt: string; sentAt: string | null; by: string
  opening: string; body: string; writtenBy: string; note: string | null; result: string
}
export type AssistantView = {
  settings: AssistantSettings; now: { day: string; opening: string; sections: BriefingSection[] }; last: Briefing | null
  agenda: AgendaRow[]; agendaDays: number
}
export type EventBody = { title: string; date: string; time: string; minutes: number; place: string; notes: string }

export const reminderChoices = [15, 30, 60, 120]
export const beforeLabel = (m: number) => m === 60 ? '1 hour before' : m === 120 ? '2 hours before' : `${m} minutes before`

export const briefingStatus = {
  Sending: { tone: 'info', label: 'Being sent' }, Sent: { tone: 'ok', label: 'Sent' }, Failed: { tone: 'bad', label: 'Not sent' },
  Nowhere: { tone: 'warn', label: 'Nowhere to send it' },
} as const

export const reminderChip = {
  waits: { tone: 'info', label: 'Reminder to come' }, sent: { tone: 'ok', label: 'Reminded' }, failed: { tone: 'bad', label: 'Reminder failed' },
  nowhere: { tone: 'warn', label: 'Nowhere to send the reminder' }, off: { tone: 'neutral', label: 'No reminder' },
} as const

/** "14:30" in the workspace's time zone, for a time field. */
export const timeValue = (iso: string, timeZone: string) =>
  new Intl.DateTimeFormat('en-GB', { timeZone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(new Date(iso))

// Day 32: the finance report and the voice notes. Mirrors Endpoints/FinanceEndpoints.cs. Managers only.
export type FinanceSettings = { enabled: boolean; day: number; hour: number; timeZone: string }
export type FinanceReport = {
  weekStart: string; status: Briefing['status']; attempts: number; claimedAt: string; sentAt: string | null; by: string
  opening: string; body: string; result: string
}
export type FinanceView = { connected: boolean; settings: FinanceSettings; last: FinanceReport | null }
export type VoiceTaskRow = {
  id: string; status: 'Waiting' | 'Working' | 'Done' | 'NoTask' | 'Failed'; by: string; spokenAt: string; seconds: number
  transcript: string | null; title: string | null; dueOn: string | null; url: string | null; note: string | null
}
export type VoiceTasksView = { connected: boolean; items: VoiceTaskRow[] }

/** Monday first; the value is .NET's DayOfWeek. */
export const reportDays = [[1, 'Monday'], [2, 'Tuesday'], [3, 'Wednesday'], [4, 'Thursday'], [5, 'Friday'], [6, 'Saturday'], [0, 'Sunday']] as const

export const voiceChip = {
  Waiting: { tone: 'info', label: 'Waiting' }, Working: { tone: 'info', label: 'Being worked on' }, Done: { tone: 'ok', label: 'Task made' },
  NoTask: { tone: 'neutral', label: 'No task in it' }, Failed: { tone: 'bad', label: 'Not in Asana' },
} as const
