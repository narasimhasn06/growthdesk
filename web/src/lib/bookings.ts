// Day 13: the booking diary and the voice booking agent.

export type BookingSettings = {
  enabled: boolean; agentId: string; title: string; defaultTitle: string; minutes: number; days: number[]
  startHour: number; endHour: number; noticeHours: number; timeZone: string; toolKeySet: boolean; hookPath: string
  upcomingCount: number; byVoiceLast7Days: number
}

export type BookingRow = {
  id: string; contactId: string; contactName: string; phone: string | null; title: string; startsAt: string; minutes: number
  status: 'Booked' | 'Cancelled'; by: string; notes: string | null; textStatus: string | null; createdAt: string
  cancelledAt: string | null; cancelledBy: string | null
}

export type SlotRow = { start: string; when: string }
export type BookingDone = { say: string; booking: BookingRow | null }

export const VOICE_BY = 'Voice agent'
export const minuteChoices = [15, 20, 30, 45, 60, 90, 120]
export const weekdays = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']

/** The date (yyyy-mm-dd) a moment falls on in the workspace's time zone. */
export const dayKey = (d: Date, timeZone: string) =>
  new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(d)

/** "10am", "2:30pm" in the workspace's time zone. */
export function timeLabel(iso: string, timeZone: string) {
  const parts = new Intl.DateTimeFormat('en-GB', { timeZone, hour: 'numeric', minute: '2-digit', hour12: true }).formatToParts(new Date(iso))
  const hour = parts.find(p => p.type === 'hour')?.value ?? ''
  const minute = parts.find(p => p.type === 'minute')?.value ?? '00'
  const ampm = (parts.find(p => p.type === 'dayPeriod')?.value ?? '').toLowerCase().replace(/\./g, '')
  return `${hour}${minute === '00' ? '' : `:${minute}`}${ampm}`
}

/** "Thu 17 Dec" for a yyyy-mm-dd key. */
export const dayLabel = (key: string) =>
  new Date(`${key}T12:00:00Z`).toLocaleDateString('en-GB', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' })

export function addDays(key: string, n: number) {
  const d = new Date(`${key}T12:00:00Z`)
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}

export function mondayOf(key: string) {
  const dow = new Date(`${key}T12:00:00Z`).getUTCDay()
  return addDays(key, -((dow + 6) % 7))
}

export const hourLabel = (h: number) => h === 0 || h === 24 ? 'midnight' : h === 12 ? '12pm' : h < 12 ? `${h}am` : `${h - 12}pm`

/** The confirmation text's state, in words. */
export const textLabel = (s: string | null) =>
  s === 'Sent' ? 'Text sent' : s === 'Queued' ? 'Text queued' : s === 'Deferred' ? 'Text waits for texting hours'
    : s === 'Blocked' ? 'No text: no SMS consent' : s === 'Failed' ? 'Text failed' : 'No text'
