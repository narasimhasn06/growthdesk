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
