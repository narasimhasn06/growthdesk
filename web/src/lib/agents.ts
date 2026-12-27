// Day 24: the Python agents service. Mirrors services/agents/app/main.py.
export interface AgentsStatus {
  workspace: string; myRole: string; canAsk: boolean; canManage: boolean; python: string
  knowledge: boolean   // false: no database is connected to the agents service
  ai: { on: boolean; provider: string; model: string; checker: string }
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

// Day 26: the agent team. Mirrors services/agents/app/runs.py.
export type RunStatus = 'Running' | 'Done' | 'Failed' | 'Interrupted' | 'Stopped'
export interface TeamRunRow { id: string; task: string; status: RunStatus; startedBy: string; startedAt: string; steps: number; costUsd: number; waiting: number }
export interface AgentStep {
  at: string; agent: string; action: string; detail: string
  inputTokens: number; outputTokens: number; costUsd: number; ms: number
}
/** What one specialist handed back. triage has items, reporting has facts, research has sources. */
export interface AgentResult {
  agent: string; instruction: string; text: string; note: string | null; failed: boolean
  items?: { conversationId: string; name: string; channel: string; why: string; next: string }[]
  facts?: { label: string; value: string }[]
  sources?: KnowledgeSource[]
}
export interface TeamRun {
  id: string; task: string; status: RunStatus; startedBy: string; startedAt: string; finishedAt: string | null
  answer: string | null; note: string | null; results: AgentResult[]; costUsd: number; steps: AgentStep[]
  checked: 'Passed' | 'Corrected' | 'Unchecked' | null   // Day 27: the second model
  actions: AgentAction[]
}

// Day 28: what the agents did or want to do, their levels and the switch. Mirrors actions.py and control.py.
export interface AgentAction {
  id: string; agent: string; label: string; result: string | null; decidedBy: string | null; decidedAt: string | null
  status: 'Waiting' | 'Working' | 'Done' | 'Failed' | 'Declined' | 'Stopped' | 'Expired' | 'Unknown'
  preview: string | null   // exactly what is sent
}
export type AgentLevel = 'alone' | 'ask' | 'never'
export interface AgentControlView {
  stopped: boolean; stoppedBy: string | null; stoppedAt: string | null; canStop: boolean; canManage: boolean
  agents: { agent: string; can: string; level: AgentLevel }[]
  history: { at: string; who: string; what: string }[]
}

// Day 29: the scores. Mirrors services/agents/app/scores.py.
export interface AgentScore {
  agent: string; tasks: number; failed: number; heldBack: number; alone: number; approved: number; declined: number
  unanswered: number; waiting: number; approvedPercent: number | null; costUsd: number
}
/** The way of the AI's suggested replies, from written to sold. */
export interface ReplyScore {
  written: number; heldBack: number; waiting: number; replaced: number; rejected: number; asWritten: number; edited: number
  usedPercent: number | null; sent: number; answered: number; bookings: number; won: number; wonValue: number
}
export interface PromptChange {
  date: string; prompt: string; what: string; model: string; before: number | null; after: number; accepted: string | null
}
export interface AgentScores {
  days: number; currency: string; creditDays: number; few: number; agents: AgentScore[]; checkerCostUsd: number
  replies: { triage: ReplyScore; inbox: ReplyScore }; prompts: PromptChange[]
}

const names: Record<string, string> = {
  manager: 'Manager', triage: 'Triage', research: 'Research', reporting: 'Reporting', checker: 'Checker', writer: 'Final answer',
}
export const agentName = (agent: string) => names[agent] ?? agent

export const runsKey = (slug: string) => ['agents', slug, 'runs']
export const controlKey = (slug: string) => ['agents', slug, 'control']
export const agentsPath = (slug: string, rest: string) => `/api/agents/w/${slug}${rest}`
