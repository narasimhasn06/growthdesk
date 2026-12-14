import { createContext, useContext } from 'react'

export type User = { id: string; email: string; name: string; roles: string[] }
export type LoginResult = { done: true } | { done: false; mfaToken: string; setupRequired: boolean }
export type AuthState = {
  user: User | null
  ready: boolean
  login: (email: string, password: string) => Promise<LoginResult>
  verifyMfa: (mfaToken: string, code: string) => Promise<string[]>
  logout: () => Promise<void>
}

let accessToken: string | null = null    // memory only, never localStorage
let refreshing: Promise<User | null> | null = null

export const getAccessToken = () => accessToken
export const setAccessToken = (token: string | null) => { accessToken = token }

export async function post(path: string, body?: unknown) {
  const res = await fetch(`/api/auth/${path}`, {
    method: 'POST',
    credentials: 'include',
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
  if (!res.ok) {
    const problem = await res.json().catch(() => null)
    throw new Error(problem?.detail ?? (res.status === 429 ? 'Too many attempts. Wait a minute and try again.' : `Sign-in failed (${res.status})`))
  }
  return res.status === 204 ? null : res.json()
}

export function mfaSetup(mfaToken: string): Promise<{ sharedKey: string; authenticatorUri: string }> {
  return post('mfa/setup', { mfaToken })
}

export function refreshSession(): Promise<User | null> {
  refreshing ??= post('refresh')
    .then(d => { accessToken = d.accessToken; return d.user as User })
    .catch(() => { accessToken = null; return null })
    .finally(() => { refreshing = null })
  return refreshing
}

export const AuthContext = createContext<AuthState | null>(null)

export function useAuth() {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider')
  return ctx
}

export const canEdit = (user: User | null) => !!user && (user.roles.includes('Admin') || user.roles.includes('Agent'))