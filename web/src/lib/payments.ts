import type { Tone } from './format'

/** Day 22: payments and access (Razorpay test mode). Amounts arrive in paise (amountMinor) and already formatted (amount). */
export interface OfferRow {
  id: string; name: string; description: string | null; amountMinor: number; amount: string; currency: string
  accessDays: number | null; active: boolean; paid: number; members: number; revenue: string
}

export type PaymentStatus = 'LinkSent' | 'Failed' | 'Paid' | 'PartlyRefunded' | 'Refunded' | 'Cancelled' | 'Expired'

export interface PaymentRow {
  id: string; offerId: string; offerName: string; contactId: string | null; name: string; email: string | null; phone: string | null
  amountMinor: number; amount: string; currency: string; status: PaymentStatus; linkId: string | null; linkUrl: string | null
  paymentId: string | null; method: string | null; refundedMinor: number; refunded: string | null; failedAttempts: number
  lastError: string | null; createdAt: string; createdBy: string; paidAt: string | null; sample: boolean; grantId: string | null
}

export type GrantState = 'Active' | 'Ended' | 'Revoked'

export interface GrantRow {
  id: string; offerId: string; offerName: string; paymentId: string | null; contactId: string | null; name: string; email: string | null
  state: GrantState; grantedAt: string; endsAt: string | null; revokedAt: string | null; revokedReason: string | null
  revokedBy: string | null; provider: string; providerState: string; providerNote: string | null; sample: boolean
}

export interface PaymentEventRow {
  id: string; topic: string; status: string; receivedAt: string; processedAt: string | null; attempts: number
  note: string | null; sample: boolean; deliveryId: string
}

export interface PaymentsOverview {
  keysSet: boolean; webhookSecretSet: boolean; testKeys: boolean; hookPath: string; publicBaseUrl: string; events: string[]
  provider: string; paidCount: number; revenue: string; members: number
  offers: OfferRow[]; payments: PaymentRow[]; grants: GrantRow[]; deliveries: PaymentEventRow[]
}

export type PaymentSampleKind = 'paid' | 'failed' | 'refund' | 'duplicate'

export interface PaymentSampleResult { kind: PaymentSampleKind; steps: string[]; payment: PaymentRow }

export const paymentSamples: { kind: PaymentSampleKind; title: string; hint: string }[] = [
  { kind: 'paid', title: 'Paid', hint: 'The link is paid; access is granted' },
  { kind: 'failed', title: 'Failed, then paid', hint: 'A declined card grants nothing; the second try does' },
  { kind: 'refund', title: 'Refunded in full', hint: 'Paid, then refunded; access is revoked' },
  { kind: 'duplicate', title: 'Same event twice', hint: 'Stored once; a second event for the payment changes nothing' },
]

const statusWords: Record<PaymentStatus, string> = {
  LinkSent: 'Link sent', Failed: 'Attempt failed', Paid: 'Paid', PartlyRefunded: 'Part refunded', Refunded: 'Refunded',
  Cancelled: 'Cancelled', Expired: 'Expired',
}
export const paymentLabel = (s: PaymentStatus) => statusWords[s] ?? s

export const paymentTone = (s: PaymentStatus): Tone =>
  s === 'Paid' ? 'ok' : s === 'Failed' ? 'warn' : s === 'Refunded' || s === 'PartlyRefunded' ? 'info' : s === 'LinkSent' ? 'neutral' : 'bad'

export const grantTone = (s: GrantState): Tone => (s === 'Active' ? 'ok' : s === 'Ended' ? 'neutral' : 'bad')

export const providerTone = (s: string): Tone => (s === 'Synced' ? 'ok' : s === 'Failed' ? 'bad' : 'neutral')

export const deliveryTone = (s: string): Tone =>
  s === 'Done' ? 'ok' : s === 'Pending' ? 'info' : s === 'Failed' ? 'warn' : s === 'Dead' ? 'bad' : 'neutral'

export const accessWords = (days: number | null) => (days === null ? 'Until revoked' : days === 1 ? '1 day' : `${days} days`)
