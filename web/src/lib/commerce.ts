// Day 17: the Shopify webhook pipeline; Day 18: the Admin API (sync, stock); Day 19: lots and recalls; Day 20: reps and wholesale.
// Mirrors services/crm/GrowthDesk.Crm.Api/Endpoints/CommerceEndpoints.cs.

export type CurrencyTotal = { currency: string; net: number; orders: number }

export type CommerceOverview = {
  shopDomain: string; secretSet: boolean; hookPath: string; publicBaseUrl: string; topics: string[]
  orders: number; ordersLast30Days: number; netLast30Days: CurrencyTotal[]; currency: string; products: number; customers: number
  pending: number; failed: number; dead: number; lastEventAt: string | null
  adminApi: boolean; shopName: string; shopCurrency: string; locationName: string; locations: number; syncedAt: string | null
  lowStockAt: number; lowStock: number
}

export type SyncResult = {
  shopName: string; currency: string; location: string | null; locations: number
  added: number; updated: number; variants: number; pages: number; capped: boolean
}

export type EventStatus = 'Pending' | 'Done' | 'Skipped' | 'Failed' | 'Dead'

export type CommerceEventRow = {
  id: string; topic: string; status: EventStatus; attempts: number; receivedAt: string; triggeredAt: string | null
  processedAt: string | null; nextAttemptAt: string | null; note: string | null; resourceId: string | null
  test: boolean; sample: boolean; deliveryId: string
}
export type CommerceEventDetail = { event: CommerceEventRow; eventId: string | null; shop: string; payload: string }

export type OrderRow = {
  id: string; externalId: number; name: string; contactId: string | null; customer: string | null; email: string | null
  total: number; refunded: number; goods: number; currency: string; financialStatus: string; fulfillmentStatus: string | null
  cancelled: boolean; items: number; discountCodes: string[]; placedAt: string; test: boolean
}
export type OrderDetail = {
  order: OrderRow; subtotal: number; discounts: number
  lines: { title: string; sku: string | null; quantity: number; left: number; price: number; lots: LineLot[] }[]
}

export type StockLevel = 'Untracked' | 'Out' | 'Low' | 'Ok'
export type VariantRow = { id: string; title: string; sku: string | null; price: number; stock: number | null; level: StockLevel }

export type ProductRow = {
  id: string; externalId: number; title: string; status: string; vendor: string | null; productType: string | null
  tags: string[]; deleted: boolean; stock: number; shopUpdatedAt: string | null; sample: boolean
  variants: VariantRow[]
}

export const levelLabel = (v: VariantRow) =>
  v.level === 'Out' ? 'Out of stock' : v.level === 'Low' ? `Low: ${v.stock}` : v.level === 'Untracked' ? 'Not tracked' : `${v.stock} in stock`

export const levelTone = (l: StockLevel) => (l === 'Out' ? 'bad' : l === 'Low' ? 'warn' : 'neutral')

export type SampleKind = 'catalog' | 'order' | 'duplicate' | 'refund-first' | 'older-update' | 'unknown'
export type SampleSent = { label: string; result: { outcome: string; eventId: string | null; note: string | null } }

/** The sample buttons, each with what it shows about the pipeline. */
export const samples: { kind: SampleKind; label: string; shows: string }[] = [
  { kind: 'catalog', label: 'Sample catalogue', shows: 'Four products with variants, SKUs and stock' },
  { kind: 'order', label: 'Sample order', shows: 'A new order; the customer becomes a contact' },
  { kind: 'duplicate', label: 'Same delivery twice', shows: 'Stored once; the second answer is "Duplicate"' },
  { kind: 'refund-first', label: 'Refund before its order', shows: 'The refund fails, waits a minute, then lands' },
  { kind: 'older-update', label: 'Late, older update', shows: 'The older product update is skipped' },
  { kind: 'unknown', label: 'Unused event', shows: 'Logged and skipped, still answered 200' },
]

export const eventTone = (s: EventStatus) =>
  s === 'Done' ? 'ok' : s === 'Failed' ? 'warn' : s === 'Dead' ? 'bad' : s === 'Pending' ? 'info' : 'neutral'

/** "$1,234.50" in the order's currency. */
export const money = (n: number, currency: string) =>
  new Intl.NumberFormat('en-US', { style: 'currency', currency: currency || 'USD' }).format(n)

/** "paid", "partially_refunded" → "Paid", "Partially refunded". */
export const words = (s: string | null) => s ? s.charAt(0).toUpperCase() + s.slice(1).replace(/_/g, ' ') : ''

// Day 19: supplier lots and recalls. Mirrors services/crm/GrowthDesk.Crm.Api/Commerce/Lots.cs.

export type LotState = 'Active' | 'Used up' | 'Expired' | 'Recalled'

export type LotRow = {
  id: string; code: string; variantId: string; productId: string; product: string; variant: string; sku: string | null
  supplier: string; supplierRef: string | null; receivedOn: string; bestBefore: string | null
  received: number; allocated: number; remaining: number; state: LotState; orders: number; customers: number
  recalledAt: string | null; recallReason: string | null; recalledBy: string | null; notes: string | null; sample: boolean
}
export type LotTraceRow = {
  orderId: string; order: string; placedAt: string; cancelled: boolean; quantity: number
  contactId: string | null; customer: string | null; email: string | null; phone: string | null
}
export type NoticeRow = { contactId: string; customer: string | null; channel: string; verdict: string; reason: string; at: string; by: string }
export type LotDetail = { lot: LotRow; trace: LotTraceRow[]; notices: NoticeRow[]; defaultSubject: string; defaultMessage: string }
export type NotifyResult = {
  queued: number; deferred: number; blocked: number; alreadyNotified: number; noContact: number; notices: NoticeRow[]
}
export type LineLot = { code: string; quantity: number; recalled: boolean }

export const lotTone = (s: LotState) => (s === 'Recalled' ? 'bad' : s === 'Expired' ? 'warn' : s === 'Active' ? 'ok' : 'neutral')
export const verdictTone = (v: string) => (v === 'Allowed' ? 'ok' : v === 'Deferred' ? 'info' : 'bad')

// Day 20: reps, commissions and wholesale accounts. Mirrors services/crm/GrowthDesk.Crm.Api/Commerce/Wholesale.cs.

export type RepTotal = { currency: string; orders: number; sales: number; pending: number; paid: number }
export type RepRow = {
  id: string; name: string; email: string | null; code: string; commissionPercent: number; active: boolean; sample: boolean
  link: string | null; orders: number; accounts: number; totals: RepTotal[]
}
export type CommissionStatus = 'Pending' | 'Paid' | 'Void'
export type CommissionRow = {
  id: string; orderId: string; order: string; placedAt: string; customer: string | null; repId: string; rep: string; repCode: string
  via: string; percent: number; basis: number; amount: number; currency: string; status: CommissionStatus; note: string | null
  paidAt: string | null; paidBy: string | null
}
export type ReorderState = 'No orders' | 'Learning' | 'Ok' | 'Due soon' | 'Due today' | 'Overdue' | 'Inactive'
export type AccountRow = {
  id: string; contactId: string; customer: string | null; email: string | null; phone: string | null; businessName: string
  repId: string | null; rep: string | null; terms: string | null; notes: string | null; active: boolean; sample: boolean; orders: number
  lastOrder: string | null; lastOrderOn: string | null; everyDays: number | null; learned: boolean; dueOn: string | null
  daysLeft: number | null; state: ReorderState; lastAlertedAt: string | null; lastRemindedAt: string | null; defaultReminder: string
}
export type CandidateRow = { contactId: string; name: string; email: string | null; orders: number; lastOrderAt: string }
export type CheckResult = { due: number; alerted: number; summary: string }
export type ReminderResult = { verdict: string; reason: string; status: string }

export const reorderTone = (s: ReorderState) =>
  s === 'Overdue' ? 'bad' : s === 'Due today' || s === 'Due soon' ? 'warn' : s === 'Ok' ? 'ok' : 'neutral'
export const commissionTone = (s: CommissionStatus) => (s === 'Paid' ? 'ok' : s === 'Pending' ? 'info' : 'neutral')

/** "2 days late", "due today", "in 5 days". */
export const dueText = (a: AccountRow) =>
  a.daysLeft === null ? '' : a.daysLeft < 0 ? `${-a.daysLeft} ${a.daysLeft === -1 ? 'day' : 'days'} late`
    : a.daysLeft === 0 ? 'due today' : `in ${a.daysLeft} ${a.daysLeft === 1 ? 'day' : 'days'}`

// Day 21: AI discount suggestions. Mirrors services/crm/GrowthDesk.Crm.Api/Commerce/Discounts.cs.

export type SuggestionKind = 'Expiring' | 'Overstock' | 'Slowing'
export type SuggestionStatus = 'Pending' | 'Live' | 'Manual' | 'Rejected'

export type SuggestionRow = {
  id: string; productId: string; productTitle: string; kind: SuggestionKind; percent: number; days: number; maxDays: number; code: string
  reason: string; pitch: string; stock: number; sold30: number; soldPrev30: number; expiringUnits: number; bestBefore: string | null
  rulePercent: number; by: 'ai' | 'rules'; model: string | null; note: string | null; costUsd: number | null; status: SuggestionStatus
  running: boolean; createdAt: string; reviewedAt: string | null; reviewedBy: string | null; reviewNote: string | null
  startsAt: string | null; endsAt: string | null; shopifyDiscountId: string | null; sample: boolean
  orders: number; sales: number; given: number; currency: string
}

export type FindResult = { looked: number; made: number; lines: string[]; summary: string }
export type ApproveResult = { suggestion: SuggestionRow; message: string }

export const kindLabel = (k: SuggestionKind) =>
  k === 'Expiring' ? 'Clear before best-before' : k === 'Overstock' ? 'Overstock' : 'Sales slowing'

export const kindTone = (k: SuggestionKind) => (k === 'Expiring' ? 'warn' : k === 'Overstock' ? 'info' : 'neutral')

/** "Live", "Create by hand", "Ended", "Rejected", "Waiting". */
export const suggestionState = (s: SuggestionRow) =>
  s.status === 'Pending' ? 'Waiting' : s.status === 'Rejected' ? 'Rejected' : !s.running ? 'Ended'
    : s.status === 'Live' ? 'Live' : s.sample ? 'Approved (sample)' : 'Create by hand'

export const suggestionTone = (s: SuggestionRow) => {
  const state = suggestionState(s)
  return state === 'Live' ? 'ok' : state === 'Create by hand' ? 'warn' : state === 'Waiting' ? 'info' : 'neutral'
}

/** The store's admin page for a new discount: admin.shopify.com/store/{handle}/discounts. */
export const shopDiscountsUrl = (shopDomain: string) =>
  `https://admin.shopify.com/store/${encodeURIComponent(shopDomain.replace(/\.myshopify\.com$/i, ''))}/discounts`
