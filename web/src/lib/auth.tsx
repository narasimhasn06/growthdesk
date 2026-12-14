import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { AuthContext, post, refreshSession, setAccessToken, type LoginResult, type User } from './session'

const IDLE_MS = 15 * 60 * 1000           // HIPAA automatic logoff

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<User | null>(null)
  const [ready, setReady] = useState(false)
  const timer = useRef<number | undefined>(undefined)
  const queryClient = useQueryClient()

  useEffect(() => { refreshSession().then(u => { setUser(u); setReady(true) }) }, [])

  const login = useCallback(async (email: string, password: string): Promise<LoginResult> => {
    const d = await post('login', { email, password })
    if (d.mfaToken) return { done: false, mfaToken: d.mfaToken, setupRequired: d.mfaSetupRequired }
    setAccessToken(d.accessToken)
    setUser(d.user)
    return { done: true }
  }, [])

  const verifyMfa = useCallback(async (mfaToken: string, code: string) => {
    const d = await post('mfa/verify', { mfaToken, code })
    setAccessToken(d.accessToken)
    setUser(d.user)
    return (d.recoveryCodes ?? []) as string[]
  }, [])

  const logout = useCallback(async () => {
    try { await post('logout') } catch { /* signed out locally anyway */ }
    setAccessToken(null)
    setUser(null)
    queryClient.clear()   // the next person to sign in must not see this user's workspaces or leads
  }, [queryClient])

  useEffect(() => {
    if (!user) return
    const reset = () => {
      window.clearTimeout(timer.current)
      timer.current = window.setTimeout(logout, IDLE_MS)
    }
    const events = ['mousemove', 'keydown', 'click', 'touchstart', 'scroll']
    events.forEach(e => window.addEventListener(e, reset, { passive: true }))
    reset()
    return () => {
      window.clearTimeout(timer.current)
      events.forEach(e => window.removeEventListener(e, reset))
    }
  }, [user, logout])

  return <AuthContext.Provider value={{ user, ready, login, verifyMfa, logout }}>{children}</AuthContext.Provider>
}