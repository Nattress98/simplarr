// Client-side preferences are scoped to the signed-in workspace. Signed-in
// users get their own keys; shared (authentication-disabled) installs keep
// the original unscoped keys so existing local preferences still work.
const SHARED_SCOPE = 'shared'

export function resolveStorageScope(
  authenticationEnabled: boolean | null | undefined,
  userId: string | null | undefined,
): string | null {
  if (authenticationEnabled === false) return SHARED_SCOPE
  if (userId) return `user:${userId}`
  return null
}

function storageKey(baseKey: string, scope: string | null): string | null {
  if (!scope) return null
  return scope === SHARED_SCOPE ? baseKey : `${baseKey}:${scope}`
}

export function readScopedJson(baseKey: string, scope: string | null): unknown {
  const key = storageKey(baseKey, scope)
  if (!key) return undefined
  try {
    return JSON.parse(localStorage.getItem(key) ?? 'null') as unknown
  } catch {
    return undefined
  }
}

export function writeScopedJson(baseKey: string, scope: string | null, value: unknown) {
  const key = storageKey(baseKey, scope)
  if (!key) return
  try {
    localStorage.setItem(key, JSON.stringify(value))
  } catch {
    // Storage may be unavailable (private mode); in-memory state still works.
  }
}

export function readScopedString(baseKey: string, scope: string | null): string {
  const key = storageKey(baseKey, scope)
  if (!key) return ''
  try {
    return localStorage.getItem(key) ?? ''
  } catch {
    return ''
  }
}

export function writeScopedString(baseKey: string, scope: string | null, value: string) {
  const key = storageKey(baseKey, scope)
  if (!key) return
  try {
    localStorage.setItem(key, value)
  } catch {
    // Storage may be unavailable (private mode); in-memory state still works.
  }
}

export function readScopedStrings(baseKey: string, scope: string | null): string[] {
  const stored = readScopedJson(baseKey, scope)
  return Array.isArray(stored) ? stored.filter((value): value is string => typeof value === 'string') : []
}
