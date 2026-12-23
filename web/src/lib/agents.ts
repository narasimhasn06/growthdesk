// Day 24: the Python agents service. Mirrors services/agents/app/main.py.
export interface AgentsStatus {
  workspace: string; myRole: string; canManage: boolean; python: string
  ai: { on: boolean; provider: string; model: string }
}
export interface AgentsTestResult { text: string; inputTokens: number; outputTokens: number; costUsd: number; ms: number }

export const agentsPath = (slug: string, rest: string) => `/api/agents/w/${slug}${rest}`
