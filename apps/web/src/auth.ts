export type AuthSession = {
  accessToken: string
  refreshToken: string
  expiresIn: number
  userId: string
  email: string
  tokenType?: string
}

export type AuthUser = {
  id: string
  email: string | null
  roles: string[]
  householdOwnerUserId?: string | null
  isHouseholdOwner?: boolean
}

type StoredSession = AuthSession & { obtainedAt: number }

const STORAGE_KEY = 'signal.session'
type Listener = (session: AuthSession | null) => void

function loadSession(): StoredSession | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (!raw) return null
    const stored = JSON.parse(raw) as Partial<StoredSession> | null
    if (!stored || typeof stored.accessToken !== 'string' || typeof stored.refreshToken !== 'string' ||
        typeof stored.userId !== 'string' || typeof stored.email !== 'string') return null
    return {
      accessToken: stored.accessToken,
      refreshToken: stored.refreshToken,
      expiresIn: typeof stored.expiresIn === 'number' ? stored.expiresIn : 900,
      userId: stored.userId,
      email: stored.email,
      tokenType: stored.tokenType ?? 'Bearer',
      obtainedAt: typeof stored.obtainedAt === 'number' ? stored.obtainedAt : Date.now(),
    }
  } catch {
    return null
  }
}

let current: StoredSession | null = loadSession()
let refreshPromise: Promise<AuthSession | null> | null = null
const listeners = new Set<Listener>()

function publicSession(session: StoredSession | null): AuthSession | null {
  if (!session) return null
  return {
    accessToken: session.accessToken,
    refreshToken: session.refreshToken,
    expiresIn: session.expiresIn,
    userId: session.userId,
    email: session.email,
    tokenType: session.tokenType,
  }
}

export function getSession(): AuthSession | null {
  return publicSession(current)
}

export function getStoredEmail(): string {
  return current?.email ?? ''
}

export function subscribeSession(listener: Listener): () => void {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

function notify() {
  const snapshot = publicSession(current)
  for (const listener of listeners) listener(snapshot)
}

export function setSession(session: AuthSession | null, obtainedAt = Date.now()) {
  current = session ? { ...session, obtainedAt } : null
  try {
    if (current) localStorage.setItem(STORAGE_KEY, JSON.stringify(current))
    else localStorage.removeItem(STORAGE_KEY)
  } catch {
    // Storage may be unavailable (private mode); the in-memory session still works.
  }
  notify()
}

export function clearSession() {
  setSession(null)
}

// Milliseconds until the access token should be refreshed proactively. Returns
// null when there is no session to refresh.
export function msUntilRefresh(): number | null {
  if (!current?.refreshToken) return null
  const lifetime = Math.max(1, current.expiresIn) * 1000
  const renewAt = current.obtainedAt + lifetime - Math.min(60_000, lifetime / 4)
  return Math.max(5_000, renewAt - Date.now())
}

export async function refreshSession(): Promise<AuthSession | null> {
  if (refreshPromise) return refreshPromise
  const refreshToken = current?.refreshToken
  if (!refreshToken) return null
  refreshPromise = (async () => {
    try {
      const response = await fetch('/api/v1/auth/refresh', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refreshToken }),
      })
      if (!response.ok) {
        if (response.status === 401 || response.status === 403) clearSession()
        return null
      }
      const session = await response.json() as AuthSession
      if (!session?.accessToken || !session?.refreshToken) {
        clearSession()
        return null
      }
      setSession(session)
      return session
    } catch {
      return null
    } finally {
      refreshPromise = null
    }
  })()
  return refreshPromise
}

function applyAuthHeader(headers: Headers, token: string) {
  if (!headers.has('Authorization')) headers.set('Authorization', `Bearer ${token}`)
}

// Fetch wrapper used by every authenticated API call. It attaches the current
// access token and transparently rotates the session once when a request gets a
// 401, so long-lived views such as the player keep working after token expiry.
export async function authFetch(input: RequestInfo | URL, init: RequestInit = {}): Promise<Response> {
  const send = (token: string | null) => {
    const headers = new Headers(init.headers)
    if (token) applyAuthHeader(headers, token)
    return fetch(input, { ...init, headers })
  }

  const token = current?.accessToken ?? null
  let response = await send(token)
  if (response.status !== 401 || !current?.refreshToken) return response

  const refreshed = await refreshSession()
  if (!refreshed) return response
  response = await send(refreshed.accessToken)
  return response
}
