// Day 30: Claude's sign-in and the connections. Mirrors gateway/GrowthDesk.Gateway/Connect.
export type ConnectRequest = {
  clientId: string | null; redirectUri: string | null; responseType: string | null; codeChallenge: string | null
  codeChallengeMethod: string | null; state: string | null; resource: string | null
}
export type ConnectAsk = { clientName: string; answerGoesTo: string; local: boolean }
export type Connection = {
  id: string; clientName: string; workspace: string; canWrite: boolean; createdAt: string; expiresAt: string; lastUsedAt: string | null
}

/** What Claude put in the address of the consent page. The gateway checks all of it. */
export const readRequest = (q: URLSearchParams): ConnectRequest => ({
  clientId: q.get('client_id'), redirectUri: q.get('redirect_uri'), responseType: q.get('response_type'),
  codeChallenge: q.get('code_challenge'), codeChallengeMethod: q.get('code_challenge_method'), state: q.get('state'), resource: q.get('resource'),
})

export const connectionsKey = ['connections']
export const mcpAddress = () => `${window.location.origin}/api/mcp`
