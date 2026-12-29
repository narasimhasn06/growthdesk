// Day 33: the content calendar. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints/ContentEndpoints.cs.
import type { Tone } from './format'

export type ContentStatus = 'Waiting' | 'Draft' | 'Approved' | 'Posted' | 'Skipped'
export type ContentScene = { seconds: number; shot: string; say: string; onScreen: string }
export type ContentSlot = { id: string | null; day: number; hour: number; channel: string; format: string; language: string; theme: string }
export type ContentPost = {
  id: string; version: number; day: string; hour: number; channel: string; format: 'Post' | 'Video'; language: 'en' | 'ar'; theme: string
  status: ContentStatus; topic: string; caption: string; hashtags: string; script: ContentScene[]; by: string; problem: string | null
  note: string | null; model: string | null; checkedBy: string | null; aiCostUsd: number | null; plannedBy: string
  decidedBy: string | null; decidedAt: string | null; maxCaption: number
}
export type ContentView = {
  week: string; today: string; timeZone: string; aiOn: boolean; facts: string; slots: ContentSlot[]; posts: ContentPost[]
}

export const channels = ['Instagram', 'Facebook', 'LinkedIn', 'YouTube', 'TikTok']
export const videoOnly = (channel: string) => channel === 'YouTube' || channel === 'TikTok'
export const maxFacts = 4000
export const maxSlots = 14

const chips: Record<ContentStatus, { tone: Tone; label: string }> = {
  Waiting: { tone: 'info', label: 'Being written' }, Draft: { tone: 'warn', label: 'To check' }, Approved: { tone: 'ok', label: 'Approved' },
  Posted: { tone: 'neutral', label: 'Posted' }, Skipped: { tone: 'neutral', label: 'Skipped' },
}
export const contentChip = (p: ContentPost): { tone: Tone; label: string } =>
  p.status === 'Draft' && p.problem ? { tone: 'bad', label: 'Held' }
    : p.status === 'Draft' && !p.caption ? { tone: 'warn', label: 'Not written' } : chips[p.status]

/** What is pasted into the channel. */
export const postText = (p: ContentPost) => [p.caption, p.hashtags].filter(Boolean).join('\n\n')

export const scriptText = (p: ContentPost) => p.script
  .map((s, i) => `Scene ${i + 1} (${s.seconds} s)\nShot: ${s.shot}${s.say ? `\nSay: ${s.say}` : ''}${s.onScreen ? `\nOn screen: ${s.onScreen}` : ''}`).join('\n\n')

export const seconds = (script: ContentScene[]) => script.reduce((sum, s) => sum + (s.seconds || 0), 0)
