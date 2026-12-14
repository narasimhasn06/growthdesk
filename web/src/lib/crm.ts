// CRM types and paths. Mirrors the records in services/crm/GrowthDesk.Crm.Api/Endpoints.
export type MemberRole = 'Manager' | 'Seat' | 'Viewer'
export type StageKind = 'Open' | 'Won' | 'Lost'

export type WorkspaceCard = {
  slug: string; name: string; industry: string; timeZone: string; currency: string
  myRole: MemberRole; contacts: number; openLeads: number
}
export type WorkspaceInfo = {
  slug: string; name: string; industry: string; timeZone: string; currency: string
  myRole: MemberRole; memberId: string | null; canEdit: boolean; canManage: boolean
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
export type LeadDetail = { lead: LeadRow; history: { at: string; fromStage: string | null; toStage: string; by: string }[] }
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
export type AuditRow = { id: number; at: string; userEmail: string | null; action: string; entity: string; entityId: string; details: string | null }

/** Path inside the current workspace: ws('harbourline', '/leads') → /api/crm/w/harbourline/leads */
export const ws = (slug: string, path = '') => `/api/crm/w/${encodeURIComponent(slug)}${path}`

export function money(value: number | null, currency: string) {
  if (value == null) return '—'
  return new Intl.NumberFormat('en-GB', { style: 'currency', currency, maximumFractionDigits: 0 }).format(value)
}

export const emptyContact: ContactBody = { firstName: '', lastName: '', email: '', phone: '', company: '', source: '', tags: [] }
