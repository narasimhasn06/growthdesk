import type { Tone } from './format'

/** Day 23: the flows that go through an automation platform (n8n, Zapier or Make). */
export interface AutomationFlow {
  key: 'intake' | 'journey' | 'access'; name: string; direction: 'in' | 'out'; what: string
  platform: string | null; target: string | null; ready: boolean; setting: string
}
export interface AutomationSource {
  id: string; name: string; kind: string; keyPrefix: string; active: boolean; lastReceivedAt: string | null; receivedCount: number
}
export interface AutomationsOverview { hookUrl: string; keyHeader: string; flows: AutomationFlow[]; sources: AutomationSource[] }
export interface AutomationTestResult { flow: string; platform: string | null; outcome: string; detail: string }

export function platformTone(p: string | null): Tone {
  return p === 'Zapier' || p === 'Make' || p === 'n8n' ? 'info' : p ? 'neutral' : 'warn'
}

/** Notified and Synced went through; Skipped and Off mean nothing is set up; Failed reached nothing. */
export function outcomeTone(o: string): Tone {
  return o === 'Notified' || o === 'Synced' ? 'ok' : o === 'Failed' ? 'bad' : 'warn'
}
