// CRM types and paths. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints.
export type MemberRole = 'Manager' | 'Seat' | 'Viewer'
export type StageKind = 'Open' | 'Won' | 'Lost'

export type WorkspaceCard = {
  slug: string; name: string; industry: string; timeZone: string; currency: string
  myRole: MemberRole; contacts: number; openLeads: number
}
export type RoutingMode = 'Manual' | 'RoundRobin'
export type WorkspaceInfo = {
  slug: string; name: string; industry: string; timeZone: string; currency: string
  myRole: MemberRole; memberId: string | null; canEdit: boolean; canManage: boolean
  defaultCountry: string; routingMode: RoutingMode
}
export type Member = { id: string; email: string; displayName: string; role: MemberRole; active: boolean; signedIn: boolean }
export type Stage = { id: string; name: string; position: number; kind: StageKind }
export type Pipeline = { id: string; name: string; isDefault: boolean; stages: Stage[] }
export type LeadRow = {
  id: string; title: string; value: number | null; contactId: string; contactName: string
  pipelineId: string; stageId: string; stageName: string; stageKind: StageKind
  assignedMemberId: string | null; assignedName: string | null; source: string
  createdAt: string; updatedAt: string; stageChangedAt: string
}
export type LeadDetail = {
  lead: LeadRow; notes: string | null; history: { at: string; fromStage: string | null; toStage: string; by: string }[]
}
export type ContactRow = {
  id: string; name: string; email: string | null; phone: string | null; company: string | null
  source: string; tags: string[]; openLeads: number; createdAt: string
}
export type ContactDetail = {
  id: string; firstName: string; lastName: string; email: string | null; phone: string | null; company: string | null
  source: string; tags: string[]; ownerMemberId: string | null; createdAt: string; updatedAt: string; leads: LeadRow[]
}
export type ContactBody = {
  firstName: string; lastName: string; email: string; phone: string; company: string; source: string; tags: string[]
}
export type Page<T> = { items: T[]; total: number; pageNumber: number; pageSize: number }
export type TagCount = { tag: string; contacts: number }

// Day 4: lead intake
export type IntakeKind = 'WebForm' | 'Quiz' | 'Zillow' | 'MetaLeadAd' | 'Api'
export type IntakeSource = {
  id: string; kind: IntakeKind; name: string; keyPrefix: string; pipelineId: string | null; pipelineName: string | null
  tags: string[]; active: boolean; createdAt: string; lastReceivedAt: string | null; receivedCount: number; hookPath: string
}
export type IntakeSourceWithKey = { source: IntakeSource; key: string }
export type IntakeOutcome = 'Created' | 'Merged' | 'Duplicate' | 'Rejected'
export type IntakeResult = {
  eventId: number | null; outcome: IntakeOutcome; reason: string | null
  contactId: string | null; leadId: string | null; assignedTo: string | null
}
export type IntakeEvent = {
  id: number; receivedAt: string; channel: string; sourceName: string | null; outcome: IntakeOutcome; reason: string | null
  contactId: string | null; contactName: string | null; leadId: string | null; leadTitle: string | null
  assignedName: string | null; summary: string
}
export type ImportPreviewRow = {
  row: number; name: string; email: string | null; phone: string | null; stage: string | null; assignTo: string | null
  outcome: 'New' | 'Merge' | 'Skip'; reason: string
}
export type ImportRowResult = {
  row: number; outcome: IntakeOutcome; reason: string | null; contactId: string | null; leadId: string | null; assignedTo: string | null
}
export type ImportResponse = {
  dryRun: boolean; mappedColumns: string[]; ignoredColumns: string[]; preview: ImportPreviewRow[]; results: ImportRowResult[]
}

export const intakeKinds: { kind: IntakeKind; label: string; hint: string }[] = [
  { kind: 'WebForm', label: 'Website form', hint: 'Any form that can post JSON or a normal HTML form post.' },
  { kind: 'Quiz', label: 'Quiz or calculator', hint: 'Answers and the result go into the lead notes.' },
  { kind: 'Zillow', label: 'Zillow (simulated)', hint: 'Portal buyer, seller and renter leads; retries are ignored by lead id.' },
  { kind: 'MetaLeadAd', label: 'Meta lead ad (simulated)', hint: 'Facebook and Instagram lead forms; GET verification uses the key.' },
  { kind: 'Api', label: 'n8n or API', hint: 'Trusted senders: may set source, stage and assignTo.' },
]
export const outcomeTone = { Created: 'ok', Merged: 'info', Duplicate: 'neutral', Rejected: 'bad' } as const

export const countries = [
  { code: 'GB', name: 'United Kingdom (+44)' }, { code: 'US', name: 'United States (+1)' }, { code: 'CA', name: 'Canada (+1)' },
  { code: 'AE', name: 'United Arab Emirates (+971)' }, { code: 'IN', name: 'India (+91)' }, { code: 'IE', name: 'Ireland (+353)' },
  { code: 'AU', name: 'Australia (+61)' },
]

export type AuditRow = { id: number; at: string; userEmail: string | null; action: string; entity: string; entityId: string; details: string | null }

/** Path inside the current workspace: ws('harbourline', '/leads') → /api/crm/w/harbourline/leads */
export const ws = (slug: string, path = '') => `/api/crm/w/${encodeURIComponent(slug)}${path}`

export function money(value: number | null, currency: string) {
  if (value == null) return '—'
  return new Intl.NumberFormat('en-GB', { style: 'currency', currency, maximumFractionDigits: 0 }).format(value)
}

export const emptyContact: ContactBody = { firstName: '', lastName: '', email: '', phone: '', company: '', source: '', tags: [] }
