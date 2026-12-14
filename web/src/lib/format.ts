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
