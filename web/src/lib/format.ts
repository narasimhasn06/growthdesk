// Formatting helpers. Lead-stage tones live with the CRM pages; message states join on Day 6.
export const formatDate = (iso: string | null | undefined) =>
  iso ? new Date(iso.length === 10 ? `${iso}T00:00:00` : iso).toLocaleDateString('en-GB', { year: 'numeric', month: 'short', day: 'numeric' }) : '—'

export const formatDateTime = (iso: string) =>
  new Date(iso.endsWith('Z') || iso.includes('+') ? iso : `${iso}Z`).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })

const labels: Record<string, string> = {}
export const statusLabel = (s: string) => labels[s] ?? s

export type Tone = 'ok' | 'warn' | 'bad' | 'info' | 'neutral'
const tones: Record<string, Tone> = { Sent: 'ok', Failed: 'bad', 'No recipients': 'warn' }
export const statusTone = (s: string): Tone => tones[s] ?? 'neutral'

/** E.164 for reading: +447700900101 → +44 7700 900101, +12025550141 → +1 202 555 0141. Anything else as stored. */
export function formatPhone(e164: string | null | undefined) {
  if (!e164) return '—'
  const m44 = /^\+44(\d{4})(\d{6})$/.exec(e164)
  if (m44) return `+44 ${m44[1]} ${m44[2]}`
  const m1 = /^\+1(\d{3})(\d{3})(\d{4})$/.exec(e164)
  if (m1) return `+1 ${m1[1]} ${m1[2]} ${m1[3]}`
  const m971 = /^\+971(\d{2})(\d{3})(\d{4})$/.exec(e164)
  if (m971) return `+971 ${m971[1]} ${m971[2]} ${m971[3]}`
  return e164
}
