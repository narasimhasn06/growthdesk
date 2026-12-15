import { getAccessToken, refreshSession } from './session'

let lastCorrelationId: string | null = null
export const getLastCorrelationId = () => lastCorrelationId

export class ApiError extends Error {
  status: number
  details: string[]
  /** The whole problem body, for extra fields such as contactId on a duplicate. */
  data: Record<string, unknown>
  constructor(message: string, status: number, details: string[] = [], data: Record<string, unknown> = {}) {
    super(message)
    this.status = status
    this.details = details
    this.data = data
  }
}

async function toError(res: Response) {
  const p = await res.json().catch(() => null)
  const details: string[] = p?.errors ? Object.values(p.errors).flat().map(String) : []
  const fallback = res.status === 403 ? 'Your role cannot do this.' : res.status === 429 ? 'Too many requests. Wait a minute.' : `Request failed (${res.status})`
  return new ApiError(p?.detail ?? p?.message ?? p?.error ?? (details.length ? 'Please fix the items below.' : fallback), res.status, details,
    p && typeof p === 'object' ? p : {})
}

async function request(path: string, init: RequestInit = {}): Promise<Response> {
  const send = () => {
    const headers = new Headers(init.headers)
    const token = getAccessToken()
    if (token) headers.set('Authorization', `Bearer ${token}`)
    return fetch(path, { ...init, headers, credentials: 'include' })
  }
  let res = await send()
  if (res.status === 401 && (await refreshSession())) res = await send()   // token expired: refresh once, retry
  lastCorrelationId = res.headers.get('X-Correlation-Id') ?? lastCorrelationId
  if (!res.ok) throw await toError(res)
  return res
}

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  return (await request(path, init)).json() as Promise<T>
}

export const apiBlob = async (path: string) => (await request(path)).blob()

export function apiPost<T>(path: string, body?: unknown): Promise<T> {
  return api<T>(path, {
    method: 'POST',
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
}

export function apiUpload<T>(path: string, file: File): Promise<T> {
  const form = new FormData()
  form.append('file', file)
  return api<T>(path, { method: 'POST', body: form })   // the browser sets the multipart header itself
}

export function apiSend<T>(method: 'PUT' | 'DELETE', path: string, body?: unknown): Promise<T> {
  return api<T>(path, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
}

/** For endpoints that answer 204 No Content. */
export async function apiAction(path: string, body?: unknown): Promise<void> {
  await request(path, {
    method: 'POST',
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
}

/** For endpoints that answer 204 No Content to a DELETE. */
export async function apiDelete(path: string): Promise<void> {
  await request(path, { method: 'DELETE' })
}

/** For PUT endpoints that answer 204 No Content. */
export async function apiPutAction(path: string, body?: unknown): Promise<void> {
  await request(path, {
    method: 'PUT',
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
}
