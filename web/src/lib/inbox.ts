// Day 7: inbox types and helpers. Mirrors services/crm/GrowthDesk.Crm.Api/Endpoints/InboxEndpoints.cs.
// Day 8 adds the AI fields (lib/ai.ts has the AI types).
import type { AiCategory, AiMood, ConversationAi } from './ai'
import type { SendVerdict, StageKind, Temperature } from './crm'
import type { Tone } from './format'

export type MessageChannel = 'Email' | 'Sms' | 'WhatsApp' | 'Telegram' | 'WebChat'
export const messageChannels: MessageChannel[] = ['Email', 'Sms', 'WhatsApp', 'Telegram', 'WebChat']
export const messageChannelLabel: Record<MessageChannel, string> = {
  Email: 'Email', Sms: 'SMS', WhatsApp: 'WhatsApp', Telegram: 'Telegram', WebChat: 'Web chat',
}
/** Short tags for the thread list, where space is tight. */
export const channelShort: Record<MessageChannel, string> = { Email: 'Email', Sms: 'SMS', WhatsApp: 'WA', Telegram: 'TG', WebChat: 'Chat' }

export type Urgency = 'High' | 'Normal' | 'Low'
export const urgencies: Urgency[] = ['High', 'Normal', 'Low']
export const urgencyTone: Record<Urgency, Tone> = { High: 'bad', Normal: 'warn', Low: 'neutral' }

export type ConversationRow = {
  id: string; contactId: string; contactName: string; company: string | null; status: 'Open' | 'Closed'
  lastChannel: MessageChannel; lastDirection: 'In' | 'Out'; lastPreview: string; lastMessageAt: string; lastInboundAt: string | null
  unread: number; assignedMemberId: string | null; assignedTo: string | null
  temperature: Temperature | null; score: number | null; optedOut: boolean; channels: MessageChannel[]
  leadId: string | null; stageId: string | null; stageName: string | null; stageKind: StageKind | null
  urgency: Urgency; urgencyReason: string
  aiUrgency: Urgency | null; aiCategory: AiCategory | null; aiMood: AiMood | null
  needsHuman: boolean; humanReason: string | null; hasDraft: boolean
  /** Day 10: the menu bot's place in the thread: Menu (waiting for a choice) or Staff (a person has it) */
  botStage: 'Menu' | 'Staff' | null; botLanguage: 'en' | 'ar' | null
}
/** A list row with the workspace it came from, so "All my workspaces" can mix them. */
export type InboxRow = ConversationRow & { slug: string; workspace: string }
export type ConversationList = { items: ConversationRow[]; total: number; unread: number }

export type MessageStatus = 'Received' | 'Queued' | 'Deferred' | 'Sent' | 'Delivered' | 'Read' | 'Blocked' | 'Failed'
export const messageStatusTone: Record<MessageStatus, Tone> = {
  Received: 'neutral', Queued: 'info', Deferred: 'warn', Sent: 'ok', Delivered: 'ok', Read: 'ok', Blocked: 'bad', Failed: 'bad',
}
export type InboxMessage = {
  id: string; direction: 'In' | 'Out'; channel: MessageChannel; subject: string | null; body: string
  status: MessageStatus; detail: string | null; at: string; statusAt: string | null; by: string
  aiCategory: AiCategory | null; aiUrgency: Urgency | null; aiMood: AiMood | null; aiBy: 'ai' | 'rules' | null
}
export type ReplyOption = { channel: MessageChannel; verdict: SendVerdict; reason: string; notBefore: string | null }
export type ConversationContact = {
  id: string; name: string; email: string | null; phone: string | null; telegramLinked: boolean
  company: string | null; source: string; tags: string[]; optedOut: boolean
}
export type ConversationView = {
  conversation: ConversationRow; contact: ConversationContact; messages: InboxMessage[]; replyOptions: ReplyOption[]
  ai: ConversationAi
}
export type ReplyResult = { message: InboxMessage; verdict: SendVerdict; reason: string; notBefore: string | null }

/** The same limits as InboxText.MaxBody on the server. */
export const maxBody = (c: MessageChannel) => (c === 'Sms' ? 1000 : 4000)

export type InboxStatus = 'open' | 'closed' | 'all'
/** Day 8: threads with an AI draft waiting, or flagged for a person. */
export type InboxReview = '' | 'draft' | 'human'
export type InboxFilters = {
  status: InboxStatus; channel: MessageChannel | ''; stageId: string; urgency: Urgency | ''; unread: boolean; search: string
  review: InboxReview
}

/** Query string for GET /inbox/conversations. The stage only means something inside one workspace. */
export function listQuery(f: InboxFilters, withStage: boolean) {
  const p = new URLSearchParams({ status: f.status, take: '100' })
  if (f.channel) p.set('channel', f.channel)
  if (f.urgency) p.set('urgency', f.urgency)
  if (f.unread) p.set('unread', 'true')
  if (f.review) p.set('review', f.review)
  if (f.search.trim()) p.set('search', f.search.trim())
  if (withStage && f.stageId) p.set('stageId', f.stageId)
  return `?${p.toString()}`
}

/** The API sends UTC times; some without the trailing Z. */
export const toDate = (iso: string) => new Date(iso.endsWith('Z') || iso.includes('+') ? iso : `${iso}Z`)

/** "now", "5m", "3h", "2d", then a short date. */
export function timeAgo(iso: string, now = Date.now()) {
  const mins = Math.max(0, Math.round((now - toDate(iso).getTime()) / 60000))
  if (mins < 1) return 'now'
  if (mins < 60) return `${mins}m`
  if (mins < 48 * 60) return `${Math.floor(mins / 60)}h`
  if (mins < 7 * 24 * 60) return `${Math.floor(mins / 1440)}d`
  return toDate(iso).toLocaleDateString('en-GB', { day: 'numeric', month: 'short' })
}

export const shortTime = (iso: string) =>
  toDate(iso).toLocaleString('en-GB', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })

export const initials = (name: string) =>
  name.split(/\s+/).filter(Boolean).slice(0, 2).map(p => p[0]!.toUpperCase()).join('') || '?'
