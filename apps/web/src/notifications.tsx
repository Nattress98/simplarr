import { useCallback, useEffect, useState } from 'react'
import { authFetch } from './auth'
import './notifications.css'

export type NotificationType = 'TeamMatchStart' | 'SportsEventStart' | 'EpgEventStart'

export type NotificationSummary = {
  id: number
  type: NotificationType
  title: string
  message: string | null
  createdAtUtc: string
  readAtUtc: string | null
  relatedEntityType: string | null
  relatedEntityId: number | null
  actionUrl: string | null
}

type NotificationPageData = {
  items: NotificationSummary[]
  totalCount: number
  unreadCount: number
  page: number
  pageSize: number
}

type NotificationSubscriptionSummary = { type: NotificationType; entityId: number; createdAtUtc: string }

type PushStatus = {
  supported: boolean
  permission: NotificationPermission | 'unsupported'
  subscribed: boolean
}

function urlBase64ToUint8Array(base64String: string): Uint8Array<ArrayBuffer> {
  const padding = '='.repeat((4 - (base64String.length % 4)) % 4)
  const base64 = (base64String + padding).replace(/-/g, '+').replace(/_/g, '/')
  const raw = window.atob(base64)
  return Uint8Array.from([...raw].map(character => character.charCodeAt(0)))
}

// The push API needs a live service worker registration (registered in
// main.tsx for every environment; on iOS it only activates once the PWA is
// installed to the home screen). Everything degrades quietly when missing.
function pushSupported(): boolean {
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window
}

export async function fetchUnreadCount(): Promise<number> {
  try {
    const response = await authFetch('/api/v1/notifications/unread-count')
    if (!response.ok) return 0
    const data = await response.json() as { count: number }
    return data.count
  } catch {
    return 0
  }
}

export async function fetchNotificationSubscriptions(): Promise<NotificationSubscriptionSummary[]> {
  const response = await authFetch('/api/v1/notifications/subscriptions')
  if (!response.ok) throw new Error('Could not load notification subscriptions.')
  return await response.json() as NotificationSubscriptionSummary[]
}

export async function setEventSubscription(type: NotificationType, entityId: number, subscribed: boolean): Promise<boolean> {
  try {
    const response = subscribed
      ? await authFetch('/api/v1/notifications/subscriptions', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ type, entityId }),
      })
      : await authFetch(`/api/v1/notifications/subscriptions/${type}/${entityId}`, { method: 'DELETE' })
    return response.ok || response.status === 404
  } catch {
    return false
  }
}

// Requests permission and registers the browser push subscription. Only called
// from the account page, so permission is never asked for implicitly.
export async function enablePushNotifications(): Promise<{ ok: boolean; message: string }> {
  if (!pushSupported()) return { ok: false, message: 'This browser cannot send push notifications. On iPhone, add Signal to your home screen first.' }
  const permission = await Notification.requestPermission()
  if (permission === 'denied') return { ok: false, message: 'Notifications are blocked in your browser settings for this site.' }
  if (permission !== 'granted') return { ok: false, message: 'Notifications were dismissed. Enable them from the browser prompt to finish.' }
  try {
    const registration = await navigator.serviceWorker.ready
    let subscription = await registration.pushManager.getSubscription()
    if (!subscription) {
      const keyResponse = await authFetch('/api/v1/push/vapid-public-key')
      if (!keyResponse.ok) return { ok: false, message: 'The server has no VAPID key configured, so push delivery is disabled.' }
      const { publicKey } = await keyResponse.json() as { publicKey: string | null }
      if (!publicKey) return { ok: false, message: 'The server has no VAPID key configured, so push delivery is disabled.' }
      subscription = await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: urlBase64ToUint8Array(publicKey) })
    }
    const json = subscription.toJSON()
    const response = await authFetch('/api/v1/push/subscriptions', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ endpoint: json.endpoint, p256dh: json.keys?.p256dh ?? null, auth: json.keys?.auth ?? null }),
    })
    if (!response.ok) return { ok: false, message: 'The subscription was accepted by the browser but the server rejected it.' }
    return { ok: true, message: 'Notifications enabled. Match starts and programme alerts will arrive on this device.' }
  } catch {
    return { ok: false, message: 'Could not register this device for push notifications.' }
  }
}

export async function disablePushNotifications(): Promise<{ ok: boolean; message: string }> {
  try {
    const registration = await navigator.serviceWorker.getRegistration()
    const subscription = await registration?.pushManager.getSubscription()
    if (!subscription) return { ok: true, message: 'Notifications disabled for this device.' }
    const endpoint = subscription.endpoint
    await subscription.unsubscribe().catch(() => undefined)
    const response = await authFetch(`/api/v1/push/subscriptions?endpoint=${encodeURIComponent(endpoint)}`, { method: 'DELETE' })
    return response.ok || response.status === 404
      ? { ok: true, message: 'Notifications disabled for this device.' }
      : { ok: false, message: 'The device was unsubscribed locally but the server could not remove it.' }
  } catch {
    return { ok: false, message: 'Could not disable notifications on this device.' }
  }
}

// Sends a test push to every subscription registered for this device, so the
// whole delivery path (VAPID signing → push service → browser) can be checked
// without waiting for a real match start.
export async function sendTestNotification(): Promise<{ ok: boolean; message: string }> {
  try {
    const response = await authFetch('/api/v1/push/test', { method: 'POST' })
    if (response.ok) {
      const data = await response.json() as { sent: number; expired: number; failed: number; total: number }
      if (data.sent > 0 && data.expired + data.failed === 0)
        return { ok: true, message: `Test notification delivered to ${data.sent} device${data.sent === 1 ? '' : 's'}. Check your notifications tray.` }
      if (data.sent > 0)
        return { ok: true, message: `Test notification delivered to ${data.sent} of ${data.total} device${data.total === 1 ? '' : 's'} (${data.expired} expired, ${data.failed} failed).` }
      return { ok: false, message: data.expired > 0
        ? 'Every stored push subscription had expired. Re-enable notifications to refresh this device.'
        : 'The push service rejected the delivery. Check the browser and push service settings.' }
    }
    const problem = await response.json().catch(() => null) as { detail?: string; title?: string } | null
    return { ok: false, message: problem?.detail ?? problem?.title ?? 'Could not send the test notification.' }
  } catch {
    return { ok: false, message: 'Could not reach the server to send a test notification.' }
  }
}

function readPushStatus(): Promise<PushStatus> {
  if (!pushSupported()) return Promise.resolve({ supported: false, permission: 'unsupported', subscribed: false })
  return (async () => {
    const registration = await navigator.serviceWorker.getRegistration().catch(() => undefined)
    const subscription = await registration?.pushManager.getSubscription().catch(() => null)
    return { supported: true, permission: Notification.permission, subscribed: subscription !== null }
  })()
}

export function NotificationSettings() {
  const [status, setStatus] = useState<PushStatus | null>(null)
  const [busy, setBusy] = useState(false)
  const [sendingTest, setSendingTest] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  useEffect(() => {
    let active = true
    void readPushStatus().then(next => { if (active) setStatus(next) })
    return () => { active = false }
  }, [])

  const enable = async () => {
    setBusy(true)
    setError('')
    setMessage('')
    const result = await enablePushNotifications()
    setMessage(result.ok ? result.message : '')
    setError(result.ok ? '' : result.message)
    setStatus(await readPushStatus())
    setBusy(false)
  }

  const disable = async () => {
    setBusy(true)
    setError('')
    setMessage('')
    const result = await disablePushNotifications()
    setMessage(result.ok ? result.message : '')
    setError(result.ok ? '' : result.message)
    setStatus(await readPushStatus())
    setBusy(false)
  }

  const sendTest = async () => {
    setSendingTest(true)
    setError('')
    setMessage('')
    const result = await sendTestNotification()
    setMessage(result.ok ? result.message : '')
    setError(result.ok ? '' : result.message)
    if (result.ok) window.dispatchEvent(new Event('signal:refresh-unread'))
    setSendingTest(false)
  }

  const enabled = status !== null && status.supported && status.subscribed && status.permission === 'granted'
  return <div className="account-panel">
    <div className="account-panel-heading"><div><p className="eyebrow">NOTIFICATIONS</p><h2>Match and programme alerts</h2></div></div>
    {status === null && <p className="auth-message" role="status">Checking this device…</p>}
    {status !== null && status.permission === 'unsupported' && <p className="account-panel-note">This browser cannot show push notifications. On iPhone and iPad, add Signal to your home screen to receive them.</p>}
    {status !== null && status.permission !== 'unsupported' && !enabled && <>
      <p className="account-panel-note">Get notified when a followed team's match kicks off, when a fixture you tapped starts, or when a programme you care about goes on air.</p>
      {status.permission === 'denied' && <p className="account-panel-note">Notifications are currently blocked for this site in your browser settings.</p>}
      <div className="account-panel-actions"><button type="button" className="secondary-button" disabled={busy} onClick={() => void enable()}>{busy ? 'Enabling…' : 'Enable notifications'}</button></div>
    </>}
    {enabled && <>
      <p className="account-panel-note">Notifications are on for this device. Alerts are still saved to your notification history even if push delivery fails.</p>
      <div className="account-panel-actions">
        <button type="button" className="secondary-button" disabled={sendingTest} onClick={() => void sendTest()}>{sendingTest ? 'Sending…' : 'Send test notification'}</button>
        <button type="button" className="secondary-button" disabled={busy} onClick={() => void disable()}>{busy ? 'Disabling…' : 'Turn off notifications'}</button>
      </div>
    </>}
    {error && <p className="auth-error" role="alert">{error}</p>}
    {message && <p className="auth-message" role="status">{message}</p>}
  </div>
}

// Keyed by string so the synthetic 'Test' category (sent by the test button)
// also gets a label; the fallback covers anything unknown.
const TYPE_LABELS: Record<string, string> = {
  TeamMatchStart: 'Match',
  SportsEventStart: 'Event',
  EpgEventStart: 'Guide',
  Test: 'Test',
}

function relativeTime(value: string) {
  const diff = Date.now() - new Date(value).getTime()
  const minutes = Math.round(diff / 60000)
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes}m ago`
  const hours = Math.round(minutes / 60)
  if (hours < 24) return `${hours}h ago`
  const days = Math.round(hours / 24)
  if (days < 7) return `${days}d ago`
  return new Date(value).toLocaleDateString([], { day: 'numeric', month: 'short' })
}

export function NotificationsPage({ onOpen }: { onOpen: (actionUrl: string) => void }) {
  const [data, setData] = useState<NotificationPageData | null>(null)
  const [loading, setLoading] = useState(true)
  const [loadingMore, setLoadingMore] = useState(false)
  const [error, setError] = useState('')

  const load = useCallback(async (page: number, append: boolean) => {
    if (append) setLoadingMore(true)
    else setLoading(true)
    setError('')
    try {
      const response = await authFetch(`/api/v1/notifications?page=${page}`)
      if (!response.ok) throw new Error('Could not load your notifications.')
      const next = await response.json() as NotificationPageData
      setData(current => append && current ? { ...next, items: [...current.items, ...next.items] } : next)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Could not load your notifications.')
    } finally {
      setLoading(false)
      setLoadingMore(false)
    }
  }, [])

  useEffect(() => { void load(1, false) }, [load])

  const markAllRead = async () => {
    await authFetch('/api/v1/notifications/read-all', { method: 'POST' }).catch(() => undefined)
    setData(current => current ? { ...current, unreadCount: 0, items: current.items.map(item => ({ ...item, readAtUtc: item.readAtUtc ?? new Date().toISOString() })) } : current)
  }

  const openNotification = async (notification: NotificationSummary) => {
    const wasUnread = notification.readAtUtc === null
    setData(current => current ? {
      ...current,
      unreadCount: wasUnread ? Math.max(0, current.unreadCount - 1) : current.unreadCount,
      items: current.items.map(item => item.id === notification.id ? { ...item, readAtUtc: item.readAtUtc ?? new Date().toISOString() } : item),
    } : current)
    if (notification.actionUrl) onOpen(notification.actionUrl)
  }

  const remove = async (id: number) => {
    const response = await authFetch(`/api/v1/notifications/${id}`, { method: 'DELETE' }).catch(() => null)
    if (!response?.ok && response?.status !== 404) return
    setData(current => current ? { ...current, totalCount: Math.max(0, current.totalCount - 1), items: current.items.filter(item => item.id !== id) } : current)
  }

  const items = data?.items ?? []
  const hasMore = data !== null && items.length < data.totalCount

  return <section className="notifications-page" aria-label="Notifications">
    <header className="notifications-header">
      <div>
        <p className="notifications-eyebrow">NOTIFICATIONS</p>
        <h1>Your alerts.</h1>
        <p className="notifications-subtitle">Match kick-offs, fixture starts and programme alerts, saved here whether or not push delivery succeeded.</p>
      </div>
      {(data?.unreadCount ?? 0) > 0 && <button type="button" className="notifications-mark-all" onClick={() => void markAllRead()}>Mark all read</button>}
    </header>
    {error && <p className="notifications-error" role="alert">{error}</p>}
    {loading && <p className="notifications-status" role="status">Loading notifications…</p>}
    {!loading && !error && items.length === 0 && <div className="notifications-empty">
      <strong>Nothing here yet</strong>
      <span>Follow a team, tap the bell on a fixture or programme, and its alerts will land in this list.</span>
    </div>}
    {items.length > 0 && <ul className="notifications-list">
      {items.map(notification => <li key={notification.id} className={`notification-row ${notification.readAtUtc === null ? 'is-unread' : ''}`}>
        <button type="button" className="notification-open" onClick={() => void openNotification(notification)}>
          <span className="notification-type">{TYPE_LABELS[notification.type] ?? 'Alert'}</span>
          <span className="notification-copy">
            <strong>{notification.title}</strong>
            {notification.message && <small>{notification.message}</small>}
          </span>
          <span className="notification-time">{relativeTime(notification.createdAtUtc)}</span>
        </button>
        <button type="button" className="notification-remove" aria-label={`Delete ${notification.title}`} title="Delete" onClick={() => void remove(notification.id)}>×</button>
      </li>)}
    </ul>}
    {hasMore && <button type="button" className="notifications-more" disabled={loadingMore} onClick={() => void load((data?.page ?? 1) + 1, true)}>{loadingMore ? 'Loading…' : 'Load more'}</button>}
  </section>
}

function BellIcon({ filled }: { filled: boolean }) {
  return <svg viewBox="0 0 24 24" fill={filled ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9" />
    <path d="M13.7 21a2 2 0 0 1-3.4 0" fill="none" />
  </svg>
}

// Bell toggle used on fixture rows, guide entries and the player. It reads its
// own subscription state so any view can drop it in without prop plumbing.
export function EventBell({ type, entityId, label }: { type: NotificationType; entityId: number; label: string }) {
  const [subscribed, setSubscribed] = useState<boolean | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    let active = true
    fetchNotificationSubscriptions()
      .then(items => { if (active) setSubscribed(items.some(item => item.type === type && item.entityId === entityId)) })
      .catch(() => { if (active) setSubscribed(false) })
    return () => { active = false }
  }, [type, entityId])

  const toggle = async () => {
    if (busy || subscribed === null) return
    setBusy(true)
    const ok = await setEventSubscription(type, entityId, !subscribed)
    if (ok) setSubscribed(current => !current)
    setBusy(false)
  }

  return <button
    type="button"
    className={`event-bell ${subscribed ? 'is-subscribed' : ''}`}
    aria-pressed={subscribed ?? false}
    aria-label={`${subscribed ? 'Stop notifying me about' : 'Notify me when'} ${label} starts`}
    title={`${subscribed ? 'Stop notifying me about' : 'Notify me when'} ${label} starts`}
    disabled={busy || subscribed === null}
    onClick={() => void toggle()}
  ><BellIcon filled={subscribed === true} /></button>
}

export { BellIcon }