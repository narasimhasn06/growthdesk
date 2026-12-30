// Day 34: short clips. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/ClipEndpoints.cs.
import type { Tone } from './format'

export type ClipVideo = {
  id: string; version: number; title: string; seconds: number; status: 'Waiting' | 'Ready'; note: string | null; model: string | null; aiCostUsd: number | null
  addedBy: string; createdAt: string; clips: number; approved: number; held: number
}
export type ClipLine = { start: number; end: number; text: string }   // milliseconds
export type Clip = {
  id: string; version: number; from: number; to: number; seconds: number; status: 'Draft' | 'Approved' | 'Posted' | 'Skipped'
  title: string; hook: string; caption: string; hashtags: string; why: string; by: string; problem: string | null; note: string | null
  checkedBy: string | null; decidedBy: string | null; decidedAt: string | null
}
export type ClipVideoList = { aiOn: boolean; videos: ClipVideo[] }
export type ClipVideoView = { aiOn: boolean; video: ClipVideo; lines: ClipLine[]; clips: Clip[] }
export type ClipWords = { from: number; to: number; title: string; hook: string; caption: string; hashtags: string }

export const clipLimits = { min: 15, max: 60, title: 100, hook: 60, caption: 500, video: 160 }

const chips: Record<Clip['status'], { tone: Tone; label: string }> = {
  Draft: { tone: 'warn', label: 'To check' }, Approved: { tone: 'ok', label: 'Approved' }, Posted: { tone: 'neutral', label: 'Posted' }, Skipped: { tone: 'neutral', label: 'Skipped' },
}
export const clipChip = (c: Clip) => c.status === 'Draft' && c.problem ? { tone: 'bad' as Tone, label: 'Held' } : chips[c.status]

/** 125400 → "2:05" */
export const clock = (ms: number) => `${Math.floor(ms / 60_000)}:${String(Math.floor(ms / 1000) % 60).padStart(2, '0')}`

/** Seconds from the first to the last sentence; null when they don't make a clip. */
export const spanSeconds = (lines: ClipLine[], from: number, to: number) =>
  from >= 1 && to >= from && to <= lines.length ? (lines[to - 1].end - lines[from - 1].start) / 1000 : null

export const clipText = (c: ClipWords) => [c.caption, c.hashtags].filter(Boolean).join('\n\n')

export const cutlistName = (title: string) => `${title.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 50) || 'video'}-cutlist.json`
