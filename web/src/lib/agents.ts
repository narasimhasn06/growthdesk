// Day 24: the Python agents service. Mirrors services/agents/app/main.py.
export interface AgentsStatus {
  workspace: string; myRole: string; canAsk: boolean; canManage: boolean; python: string
  knowledge: boolean   // false: no database is connected to the agents service
  ai: { on: boolean; provider: string; model: string }
}
export interface AgentsTestResult { text: string; inputTokens: number; outputTokens: number; costUsd: number; ms: number }

// Day 25: the knowledge base. Mirrors services/agents/app/documents.py.
export interface KnowledgeDocument {
  id: string; title: string; addedBy: string; addedAt: string; characters: number; passages: number
  byMeaning: boolean   // false: found by its words only
}
export interface DocumentText { id: string; title: string; body: string }
export interface AddResult { added: number; note: string | null }
export interface KnowledgeSource { documentId: string; title: string; heading: string; text: string }
export interface KnowledgeAnswer {
  answer: string | null; note: string | null; sources: KnowledgeSource[]; search: string
  inputTokens: number; outputTokens: number; costUsd: number
}

export const agentsPath = (slug: string, rest: string) => `/api/agents/w/${slug}${rest}`
