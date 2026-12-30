import { Fragment, useEffect, useRef, useState, type FormEvent, type MouseEvent } from 'react'
import './App.css'
import './auth.css'
import './providers.css'
import './account.css'
import './live.css'
import './sports.css'
import SportPage, { type SportsBroadcast, type TeamSummary } from './sports'
import HomeDashboard from './home'
import {
  HLS_PLAYER_CONFIG,
  MPEGTS_PLAYER_CONFIG,
  audioCodecLabel,
  audioCompatEnabled,
  canUseAudioCompat,
  isCompatAudioCodec,
  unsupportedAudioMessage,
} from './playerSupport'
import type { AudioCompatSession, AudioCompatStatus } from './audioCompat'
import {
  authFetch,
  clearSession,
  getSession,
  msUntilRefresh,
  refreshSession,
  setSession,
  subscribeSession,
  type AuthSession,
  type AuthUser,
} from './auth'
import { readScopedJson, resolveStorageScope, writeScopedJson } from './userStorage'
import { BellIcon, EventBell, NotificationSettings, NotificationsPage, fetchUnreadCount } from './notifications'

type Installation = {
  name: string
  authenticationEnabled: boolean
  localRegistrationEnabled: boolean
  initialAdminSetupRequired: boolean
  emailVerificationRequired?: boolean
}
type ApiState = 'loading' | 'connected' | 'offline'
type AuthScreen = 'off' | 'checking' | 'setup' | 'login' | 'register' | 'forgot' | 'reset' | 'verify' | 'invite' | 'authenticated'
type AuthLink = { kind: 'verify' | 'reset' | 'invite'; email: string; token: string } | null
type AppPage = 'home' | 'sports' | 'live' | 'guide' | 'notifications' | 'account'
type Provider = { id: number; name: string; type: 'm3u' | 'xtream'; createdAtUtc: string; lastTestedAtUtc: string | null; lastSyncedAtUtc: string | null; lastChannelCount: number | null }
type HouseholdMember = { id: string; email: string | null; isOwner: boolean }
type HouseholdInviteSummary = { id: string; email: string; createdAtUtc: string; expiresAtUtc: string }
type HouseholdSummary = { ownerUserId: string; ownerEmail: string; isOwner: boolean; members: HouseholdMember[]; invites: HouseholdInviteSummary[] }
type ProviderDraft = { name: string; type: 'm3u' | 'xtream'; url: string; username: string; password: string }
type ProviderTest = { channelCount: number; channels: { name: string; category: string | null; language: string | null }[] }
type LiveChannel = { id: number; providerId: number; providerName: string; name: string; originalName: string; logoUrl: string | null; category: string | null; language: string | null; country: string | null; channelNumber: string | null; quality: string | null; epgChannelId: string | null; isFavorite: boolean; lastSeenAtUtc: string }
type LiveChannelPage = { items: LiveChannel[]; totalCount: number; page: number; pageSize: number; categories: string[]; languages: string[]; qualities: string[] }
type ProviderSync = { providerId: number; channelCount: number; addedCount: number; updatedCount: number; syncedAtUtc: string }
type ResolvedStream = { url: string; isHls: boolean; isTransportStream: boolean }
type UserPreferences = {
  scope: string | null
  favoriteCategories: string[]
  followedTeams: TeamSummary[]
  followedSports: string[]
}

function readUserPreferences(scope: string | null): UserPreferences {
  const categories = readScopedJson('signal.favoriteCategories', scope)
  const teams = readScopedJson('signal.followedTeams', scope)
  const sports = readScopedJson('signal.followedSports', scope)
  return {
    scope,
    favoriteCategories: Array.isArray(categories)
      ? categories.filter((value): value is string => typeof value === 'string')
      : [],
    followedTeams: Array.isArray(teams)
      ? teams.filter((item): item is TeamSummary => Boolean(item) && typeof item === 'object' &&
        typeof (item as TeamSummary).id === 'number' && typeof (item as TeamSummary).name === 'string')
      : [],
    followedSports: Array.isArray(sports)
      ? sports.filter((value): value is string => typeof value === 'string')
      : [],
  }
}

function selectedChannelIdFromUrl() {
  const value = new URLSearchParams(window.location.search).get('channel')
  if (!value || !/^\d+$/.test(value)) return null
  const id = Number(value)
  return Number.isSafeInteger(id) && id > 0 ? id : null
}

function initialAppPage(): AppPage {
  const page = window.location.hash.slice(1)
  if (page === 'sports' || page === 'live' || page === 'guide' || page === 'home' || page === 'notifications' || page === 'account') return page
  return selectedChannelIdFromUrl() === null ? 'home' : 'live'
}

function updateAppUrl(page: AppPage, channelId: number | null = null) {
  const url = new URL(window.location.href)
  if (channelId === null) url.searchParams.delete('channel')
  else url.searchParams.set('channel', String(channelId))
  url.hash = `#${page}`
  window.history.replaceState(null, '', `${url.pathname}${url.search}${url.hash}`)
}

// Pushes a history entry so the browser back/forward buttons can walk the
// views without reloading. Skips the push when the URL is already current,
// e.g. clicking the nav link for the page you are on.
function pushAppState(page: AppPage, channelId: number | null = null) {
  const url = new URL(window.location.href)
  if (channelId === null) url.searchParams.delete('channel')
  else url.searchParams.set('channel', String(channelId))
  url.hash = `#${page}`
  const next = `${url.pathname}${url.search}${url.hash}`
  const current = `${window.location.pathname}${window.location.search}${window.location.hash}`
  if (next === current) return
  window.history.pushState({ page, channelId }, '', next)
}

function readAuthLink(): AuthLink {
  const params = new URLSearchParams(window.location.search)
  const verifyEmail = params.get('verifyEmail')
  const verifyToken = params.get('verifyToken')
  if (verifyEmail && verifyToken) return { kind: 'verify', email: verifyEmail, token: verifyToken }
  const resetEmail = params.get('resetEmail')
  const resetToken = params.get('resetToken')
  if (resetEmail && resetToken) return { kind: 'reset', email: resetEmail, token: resetToken }
  const inviteEmail = params.get('inviteEmail')
  const inviteToken = params.get('inviteToken')
  if (inviteEmail && inviteToken) return { kind: 'invite', email: inviteEmail, token: inviteToken }
  return null
}

function clearAuthLinkFromUrl() {
  const url = new URL(window.location.href)
  for (const key of ['verifyEmail', 'verifyToken', 'resetEmail', 'resetToken', 'inviteEmail', 'inviteToken']) url.searchParams.delete(key)
  window.history.replaceState(null, '', `${url.pathname}${url.search}${url.hash}`)
}

function App() {
  const [installation, setInstallation] = useState<Installation | null>(null)
  const [apiState, setApiState] = useState<ApiState>('loading')
  const [authScreen, setAuthScreen] = useState<AuthScreen>('checking')
  const [session, setSessionState] = useState<AuthSession | null>(() => getSession())
  const [authLink, setAuthLink] = useState<AuthLink>(() => readAuthLink())
  const [signedInAs, setSignedInAs] = useState(() => getSession()?.email ?? '')
  const [isAdmin, setIsAdmin] = useState(false)
  const [needsVerification, setNeedsVerification] = useState(false)
  const [email, setEmail] = useState(() => readAuthLink()?.email ?? '')
  const [password, setPassword] = useState('')
  const [authMessage, setAuthMessage] = useState('')
  const [authError, setAuthError] = useState('')
  const [authBusy, setAuthBusy] = useState(false)
  const [household, setHousehold] = useState<HouseholdSummary | null>(null)
  const [householdLoading, setHouseholdLoading] = useState(false)
  const [householdError, setHouseholdError] = useState('')
  const [householdMessage, setHouseholdMessage] = useState('')
  const [householdBusy, setHouseholdBusy] = useState(false)
  const [householdVersion, setHouseholdVersion] = useState(0)
  const [isHouseholdOwner, setIsHouseholdOwner] = useState(false)
  const [inviteEmail, setInviteEmail] = useState('')
  const [deletePassword, setDeletePassword] = useState('')
  const [deleteConfirm, setDeleteConfirm] = useState(false)
  const [deleteError, setDeleteError] = useState('')
  const [deleteBusy, setDeleteBusy] = useState(false)
  const [providers, setProviders] = useState<Provider[]>([])
  // Household members share the owner's providers but cannot change them;
  // owner-only actions are hidden from members.
  const canManageProviders = authScreen !== 'authenticated' || isHouseholdOwner
  const [providerFormOpen, setProviderFormOpen] = useState(false)
  const [editingProviderId, setEditingProviderId] = useState<number | null>(null)
  const [providerDraft, setProviderDraft] = useState<ProviderDraft>({ name: '', type: 'm3u', url: '', username: '', password: '' })
  const [providerTest, setProviderTest] = useState<ProviderTest | null>(null)
  const [providerError, setProviderError] = useState('')
  const [providerMessage, setProviderMessage] = useState('')
  const [providerBusy, setProviderBusy] = useState(false)
  const [appPage, setAppPage] = useState<AppPage>(initialAppPage)
  const [channelPage, setChannelPage] = useState<LiveChannelPage>({ items: [], totalCount: 0, page: 1, pageSize: 100, categories: [], languages: [], qualities: [] })
  const [channelSearch, setChannelSearch] = useState('')
  const [channelCategory, setChannelCategory] = useState('')
  const [channelProvider, setChannelProvider] = useState('')
  const [channelLanguage, setChannelLanguage] = useState('')
  const [channelQuality, setChannelQuality] = useState('')
  const preferenceScope = resolveStorageScope(installation?.authenticationEnabled, session?.userId)
  const [userPreferences, setUserPreferences] = useState<UserPreferences>(() => readUserPreferences(preferenceScope))
  const favoriteCategories = userPreferences.favoriteCategories
  const followedTeams = userPreferences.followedTeams
  const followedSports = userPreferences.followedSports
  const [sportsTeam, setSportsTeam] = useState('')
  const [sportsSport, setSportsSport] = useState('')
  const [channelPageNumber, setChannelPageNumber] = useState(1)
  const [channelReloadVersion, setChannelReloadVersion] = useState(0)
  const [channelsLoading, setChannelsLoading] = useState(false)
  const [channelsError, setChannelsError] = useState('')
  const [playingChannel, setPlayingChannel] = useState<LiveChannel | null>(null)
  const [playbackRestoreError, setPlaybackRestoreError] = useState('')
  const selectedChannelId = selectedChannelIdFromUrl()
  const [syncBusy, setSyncBusy] = useState(false)
  const [syncMessage, setSyncMessage] = useState('')
  const [syncError, setSyncError] = useState('')
  const providerSectionRef = useRef<HTMLDivElement>(null)
  const providerNameRef = useRef<HTMLInputElement>(null)
  const accountEmailRef = useRef<HTMLInputElement>(null)
  const guideFeedRef = useRef<{ key: string; items: LiveChannel[] }>({ key: '', items: [] })
  const guideRequestedLengthRef = useRef(-1)

  useEffect(() => subscribeSession(next => setSessionState(next)), [])

  const [unreadCount, setUnreadCount] = useState(0)
  useEffect(() => {
    if (apiState !== 'connected' || (authScreen !== 'off' && authScreen !== 'authenticated')) {
      setUnreadCount(0)
      return
    }
    let active = true
    const load = () => { void fetchUnreadCount().then(count => { if (active) setUnreadCount(count) }) }
    load()
    // Poll so alerts created by the background scheduler appear without a reload.
    const timer = window.setInterval(load, 60_000)
    // Actions that create a notification directly (e.g. the test button) can
    // request an immediate badge refresh instead of waiting for the poll.
    window.addEventListener('signal:refresh-unread', load)
    return () => { active = false; window.clearInterval(timer); window.removeEventListener('signal:refresh-unread', load) }
  }, [apiState, authScreen, session?.userId, appPage])

  // Mirror followed teams into server-side TeamMatchStart subscriptions so the
  // scheduler can announce kick-offs even when no browser is open.
  useEffect(() => {
    if (apiState !== 'connected' || (authScreen !== 'off' && authScreen !== 'authenticated')) return
    let active = true
    void (async () => {
      try {
        const response = await authFetch('/api/v1/notifications/subscriptions')
        if (!response.ok || !active) return
        const subscriptions = await response.json() as { type: string; entityId: number }[]
        const teamSubscriptions = subscriptions.filter(item => item.type === 'TeamMatchStart')
        const wanted = new Set(followedTeams.map(team => team.id))
        const existing = new Set(teamSubscriptions.map(item => item.entityId))
        await Promise.allSettled([
          ...followedTeams.filter(team => !existing.has(team.id)).map(team =>
            authFetch('/api/v1/notifications/subscriptions', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ type: 'TeamMatchStart', entityId: team.id }),
            })),
          ...teamSubscriptions.filter(item => !wanted.has(item.entityId)).map(item =>
            authFetch(`/api/v1/notifications/subscriptions/TeamMatchStart/${item.entityId}`, { method: 'DELETE' })),
        ])
      } catch { /* the bell toggles still work without this sync */ }
    })()
    return () => { active = false }
  }, [apiState, authScreen, session?.userId, followedTeams])

  useEffect(() => {
    if (!session) return
    const delay = msUntilRefresh()
    if (delay === null) return
    const timer = window.setTimeout(() => { void refreshSession() }, delay)
    return () => window.clearTimeout(timer)
  }, [session])

  useEffect(() => {
    if (apiState !== 'connected' || !installation?.authenticationEnabled) return
    if (session === null && authScreen === 'authenticated') {
      setAuthScreen('login')
      setSignedInAs('')
      setIsAdmin(false)
      setHousehold(null)
      setPlayingChannel(null)
      setPlaybackRestoreError('')
      setAuthMessage('Your session expired. Sign in again.')
    }
  }, [apiState, installation, session, authScreen])

  useEffect(() => {
    if (apiState !== 'connected' || (authScreen !== 'off' && authScreen !== 'authenticated')) return
    authFetch('/api/v1/providers')
      .then(async response => { if (!response.ok) throw new Error('Could not load providers.'); return response.json() as Promise<Provider[]> })
      .then(setProviders)
      .catch(() => setProviders([]))
  }, [apiState, authScreen, session?.userId])

  useEffect(() => {
    if (!providerFormOpen || appPage !== 'account') return
    providerSectionRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
    providerNameRef.current?.focus({ preventScroll: true })
  }, [providerFormOpen, appPage])

  useEffect(() => {
    if (apiState !== 'connected' || authScreen !== 'authenticated' || appPage !== 'account') return
    let active = true
    setHouseholdLoading(true)
    setHouseholdError('')
    authFetch('/api/v1/auth/household')
      .then(async response => {
        if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not load your household.'))
        return await response.json() as HouseholdSummary
      })
      .then(data => { if (active) { setHousehold(data); setHouseholdLoading(false) } })
      .catch(error => {
        if (!active) return
        setHouseholdError(error instanceof Error ? error.message : 'Could not load your household.')
        setHouseholdLoading(false)
      })
    return () => { active = false }
  }, [apiState, authScreen, appPage, householdVersion])

  useEffect(() => {
    guideRequestedLengthRef.current = -1
    setChannelPageNumber(1)
  }, [appPage, channelSearch, channelCategory, channelProvider, channelLanguage, channelQuality])

  useEffect(() => {
    if ((appPage !== 'live' && appPage !== 'guide') || apiState !== 'connected' || (authScreen !== 'off' && authScreen !== 'authenticated')) return
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setChannelsLoading(true)
      setChannelsError('')
      const params = new URLSearchParams({ page: String(channelPageNumber), pageSize: '100' })
      if (channelSearch.trim()) params.set('search', channelSearch.trim())
      if (channelCategory === '__favorites') params.set('favorites', 'true')
      else if (channelCategory) params.set('category', channelCategory)
      if (channelProvider) params.set('providerId', channelProvider)
      if (channelLanguage) params.set('language', channelLanguage)
      if (channelQuality) params.set('quality', channelQuality)
      try {
        const response = await providerRequest(`/api/v1/channels?${params}`, { signal: controller.signal })
        if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not load live channels.'))
        const data = await response.json() as LiveChannelPage
        if (appPage === 'guide') {
          const key = channelQueryKey
          if (guideFeedRef.current.key !== key || channelPageNumber === 1) {
            guideFeedRef.current = { key, items: data.items }
          } else {
            const seen = new Set(guideFeedRef.current.items.map(item => item.id))
            guideFeedRef.current = { key, items: [...guideFeedRef.current.items, ...data.items.filter(item => !seen.has(item.id))] }
          }
          setChannelPage({ ...data, items: guideFeedRef.current.items, page: channelPageNumber })
        } else {
          setChannelPage(data)
        }
      } catch (error) {
        if (!controller.signal.aborted) setChannelsError(error instanceof Error ? error.message : 'Could not load live channels.')
      } finally {
        if (!controller.signal.aborted) setChannelsLoading(false)
      }
    }, 120)
    return () => { window.clearTimeout(timer); controller.abort() }
  }, [appPage, apiState, authScreen, session?.userId, channelSearch, channelCategory, channelProvider, channelLanguage, channelQuality, channelPageNumber, channelReloadVersion])

  useEffect(() => {
    setUserPreferences(current => current.scope === preferenceScope ? current : readUserPreferences(preferenceScope))
  }, [preferenceScope])

  useEffect(() => {
    if (userPreferences.scope !== preferenceScope) return
    writeScopedJson('signal.favoriteCategories', preferenceScope, userPreferences.favoriteCategories)
    writeScopedJson('signal.followedTeams', preferenceScope, userPreferences.followedTeams)
    writeScopedJson('signal.followedSports', preferenceScope, userPreferences.followedSports)
  }, [preferenceScope, userPreferences])

  // Handle browser back/forward navigation
  useEffect(() => {
    const handlePopState = (event: PopStateEvent) => {
      // Entries pushed before this build carry no state; fall back to the URL.
      const state = event.state as { page?: AppPage } | null
      const page = state?.page ?? initialAppPage()
      setPlaybackRestoreError('')
      if (page === 'sports') {
        setPlayingChannel(null)
        setAppPage('sports')
        return
      }
      if (page === 'live' || page === 'guide') {
        // Clearing the channel lets the restore effect below re-fetch
        // whichever channel the popped URL points at.
        setPlayingChannel(null)
        setAppPage(page)
        return
      }
      if (page === 'notifications') {
        setPlayingChannel(null)
        setAppPage('notifications')
        return
      }
      if (page === 'account') {
        setPlayingChannel(null)
        setAppPage('account')
        return
      }
      setPlayingChannel(null)
      setAppPage('home')
    }
    window.addEventListener('popstate', handlePopState)
    return () => window.removeEventListener('popstate', handlePopState)
  }, [])

  useEffect(() => {
    let active = true
    const initialLink = readAuthLink()
    Promise.all([fetch('/api/v1/health'), fetch('/api/v1/installation')])
      .then(async ([health, config]) => {
        if (!health.ok || !config.ok) throw new Error('API unavailable')
        const data = (await config.json()) as Installation
        if (!active) return
        setInstallation(data)
        setApiState('connected')
        if (!data.authenticationEnabled) {
          // A private local installation has no sign-in, so the visitor owns
          // the install: grant admin access (e.g. the sports sync button).
          setAuthScreen('off')
          setIsAdmin(true)
          return
        }
        if (initialLink?.kind === 'verify') {
          setAuthScreen('verify')
          return
        }
        if (initialLink?.kind === 'reset') {
          setAuthScreen('reset')
          return
        }
        if (initialLink?.kind === 'invite') {
          setAuthScreen('invite')
          return
        }
        const existing = getSession()
        if (!existing) {
          setAuthScreen(data.initialAdminSetupRequired ? 'setup' : 'login')
          return
        }
        setAuthScreen('checking')
        try {
          const meResponse = await authFetch('/api/v1/auth/me')
          if (!meResponse.ok) {
            clearSession()
            if (active) setAuthScreen(data.initialAdminSetupRequired ? 'setup' : 'login')
            return
          }
          const me = await meResponse.json() as AuthUser
          if (!active) return
          setSessionState(getSession())
          setSignedInAs(me.email ?? getSession()?.email ?? '')
          setIsAdmin(me.roles.includes('Administrator'))
          setIsHouseholdOwner(me.isHouseholdOwner ?? true)
          setAuthScreen('authenticated')
          const channelId = selectedChannelIdFromUrl()
          if (channelId !== null) {
            setAppPage('live')
            updateAppUrl('live', channelId)
          }
        } catch {
          clearSession()
          if (active) setAuthScreen(data.initialAdminSetupRequired ? 'setup' : 'login')
        }
      })
      .catch(() => { if (active) setApiState('offline') })
    return () => { active = false }
  }, [])

  useEffect(() => {
    if (!authLink || authLink.kind !== 'verify') return
    let active = true
    setAuthBusy(true)
    fetch('/api/v1/auth/verify-email', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: authLink.email, token: authLink.token }),
    }).then(async response => {
      if (!response.ok) throw new Error(await getErrorMessage(response, 'This verification link is invalid or has expired.'))
      if (!active) return
      setAuthBusy(false)
      clearAuthLinkFromUrl()
      setAuthLink(null)
      setEmail(authLink.email)
      setAuthScreen('login')
      setNeedsVerification(false)
      setAuthError('')
      setAuthMessage('Email verified. You can sign in now.')
    }).catch(error => {
      if (!active) return
      setAuthBusy(false)
      clearAuthLinkFromUrl()
      setAuthLink(null)
      setEmail(authLink.email)
      setAuthScreen('login')
      setAuthMessage('')
      setAuthError(error instanceof Error ? error.message : 'This verification link is invalid or has expired.')
    })
    return () => { active = false }
  }, [authLink])

  useEffect(() => {
    // 'checking' is the initial state while a saved session is being restored;
    // demoting to home here would bounce a refreshed #account/#live page back.
    if ((appPage === 'live' || appPage === 'guide' || appPage === 'sports' || appPage === 'notifications' || appPage === 'account') && (authScreen !== 'off' && authScreen !== 'authenticated' && authScreen !== 'checking')) {
      setAppPage('home')
      updateAppUrl('home', selectedChannelId)
      return
    }
    if (appPage === 'sports' && apiState !== 'connected' && apiState !== 'loading') {
      setAppPage('home')
      updateAppUrl('home')
      return
    }
  }, [appPage, authScreen, apiState, selectedChannelId])

  useEffect(() => {
    if (selectedChannelId === null || (appPage !== 'live' && appPage !== 'guide') ||
        apiState !== 'connected' || (authScreen !== 'off' && authScreen !== 'authenticated') ||
        playingChannel?.id === selectedChannelId)
      return

    const controller = new AbortController()
    authFetch(`/api/v1/channels/${selectedChannelId}`, { signal: controller.signal })
      .then(async response => {
        if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not restore the selected channel.'))
        return await response.json() as LiveChannel
      })
      .then(channel => {
        if (!controller.signal.aborted) {
          setPlaybackRestoreError('')
          setPlayingChannel(channel)
        }
      })
      .catch(error => {
        if (!controller.signal.aborted)
          setPlaybackRestoreError(error instanceof Error ? error.message : 'Could not restore the selected channel.')
      })
    return () => controller.abort()
  }, [selectedChannelId, appPage, apiState, authScreen, session?.userId, playingChannel])

  const register = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    try {
      const response = await fetch('/api/v1/auth/register', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not create this account.'))
      const result = await response.json().catch(() => null) as { verificationRequired?: boolean; verificationSent?: boolean } | null
      setPassword('')
      setAuthScreen('login')
      if (result?.verificationRequired) {
        setNeedsVerification(true)
        setAuthMessage(result.verificationSent
          ? 'Account created. Check your email for a verification link before signing in.'
          : 'Account created, but the verification email could not be sent. Use "Resend verification email" below.')
      } else {
        setNeedsVerification(false)
        setAuthMessage('Account created. Sign in to continue.')
      }
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not create this account.')
    } finally {
      setAuthBusy(false)
    }
  }

  const loadCurrentUser = async () => {
    const meResponse = await authFetch('/api/v1/auth/me')
    if (!meResponse.ok) throw new Error('Could not load your account.')
    const me = await meResponse.json() as AuthUser
    setIsAdmin(me.roles.includes('Administrator'))
    setIsHouseholdOwner(me.isHouseholdOwner ?? true)
    if (me.email) setSignedInAs(me.email)
  }

  const login = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    setNeedsVerification(false)
    try {
      const response = await fetch('/api/v1/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password }),
      })
      if (!response.ok) {
        const body = await response.json().catch(() => null) as { error?: string; detail?: string; title?: string; code?: string } | null
        if (response.status === 403 && body?.code === 'email_not_verified') {
          setNeedsVerification(true)
          throw new Error(body.error ?? 'Verify your email address before signing in.')
        }
        throw new Error(body?.detail ?? body?.error ?? 'Email or password was not accepted.')
      }
      const nextSession = (await response.json()) as AuthSession
      setSession(nextSession)
      setSignedInAs(nextSession.email)
      setPassword('')
      await loadCurrentUser()
      setAuthScreen('authenticated')
      const channelId = selectedChannelIdFromUrl()
      if (channelId !== null) {
        setAppPage('live')
        updateAppUrl('live', channelId)
      }
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not sign in.')
    } finally {
      setAuthBusy(false)
    }
  }

  const resendVerification = async () => {
    if (!email.trim()) {
      setAuthError('Enter your email address first.')
      return
    }
    setAuthBusy(true)
    setAuthError('')
    try {
      const response = await fetch('/api/v1/auth/resend-verification', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not send the verification email.'))
      setAuthMessage('If this account still needs verification, a new link is on its way.')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not send the verification email.')
    } finally {
      setAuthBusy(false)
    }
  }

  const forgotPassword = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    try {
      const response = await fetch('/api/v1/auth/forgot-password', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not request a password reset.'))
      setAuthMessage('If an account exists for that email, a password reset link has been sent.')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not request a password reset.')
    } finally {
      setAuthBusy(false)
    }
  }

  const resetPassword = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (!authLink || authLink.kind !== 'reset') return
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    try {
      const response = await fetch('/api/v1/auth/reset-password', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: authLink.email, token: authLink.token, newPassword: password }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'This password reset link is invalid or has expired.'))
      clearAuthLinkFromUrl()
      setAuthLink(null)
      setEmail(authLink.email)
      setPassword('')
      setAuthScreen('login')
      setAuthMessage('Password updated. Sign in with your new password.')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not reset your password.')
    } finally {
      setAuthBusy(false)
    }
  }

  const acceptInvite = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (!authLink || authLink.kind !== 'invite') return
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    try {
      const response = await fetch('/api/v1/auth/accept-invite', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: authLink.email, token: authLink.token, password }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'This invitation link is invalid or has expired.'))
      clearAuthLinkFromUrl()
      setAuthLink(null)
      setEmail(authLink.email)
      setPassword('')
      setAuthScreen('login')
      setAuthMessage('Your account has been created. Sign in to continue.')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not accept this invitation.')
    } finally {
      setAuthBusy(false)
    }
  }

  const logout = async () => {
    await authFetch('/api/v1/auth/logout', { method: 'POST' }).catch(() => undefined)
    clearSession()
    setSessionState(null)
    setSignedInAs('')
    setIsAdmin(false)
    setIsHouseholdOwner(false)
    setHousehold(null)
    setHouseholdError('')
    setHouseholdMessage('')
    setInviteEmail('')
    setAuthScreen('login')
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    if (appPage === 'account') setAppPage('home')
    updateAppUrl('home')
    setAuthMessage('You have signed out.')
  }

  const deleteAccount = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setDeleteBusy(true)
    setDeleteError('')
    try {
      const response = await authFetch('/api/v1/auth/delete-account', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ password: deletePassword }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not delete your account.'))
      clearSession()
      setSessionState(null)
      setSignedInAs('')
      setIsAdmin(false)
      setIsHouseholdOwner(false)
      setProviders([])
      setHousehold(null)
      setHouseholdError('')
      setHouseholdMessage('')
      setInviteEmail('')
      setProviderFormOpen(false)
      setEditingProviderId(null)
      setProviderDraft({ name: '', type: 'm3u', url: '', username: '', password: '' })
      setProviderTest(null)
      setProviderError('')
      setProviderMessage('')
      setDeletePassword('')
      setDeleteConfirm(false)
      setPlayingChannel(null)
      setPlaybackRestoreError('')
      setAppPage('home')
      updateAppUrl('home')
      setAuthError('')
      setAuthMessage('Your details have been deleted. Sign in again with another account.')
      setAuthScreen('login')
    } catch (error) {
      setDeleteError(error instanceof Error ? error.message : 'Could not delete your account.')
    } finally {
      setDeleteBusy(false)
    }
  }

  const sendHouseholdInvite = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const address = inviteEmail.trim()
    if (!address) {
      setHouseholdError('Enter the email address you want to invite.')
      return
    }
    setHouseholdBusy(true)
    setHouseholdError('')
    setHouseholdMessage('')
    try {
      const response = await authFetch('/api/v1/auth/invites', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: address }),
      })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not send this invitation.'))
      setInviteEmail('')
      setHouseholdMessage('Invitation sent. They will get a link to set a password and join your household.')
      setHouseholdVersion(version => version + 1)
    } catch (error) {
      setHouseholdError(error instanceof Error ? error.message : 'Could not send this invitation.')
    } finally {
      setHouseholdBusy(false)
    }
  }

  const revokeHouseholdInvite = async (invite: HouseholdInviteSummary) => {
    setHouseholdBusy(true)
    setHouseholdError('')
    try {
      const response = await authFetch(`/api/v1/auth/invites/${invite.id}`, { method: 'DELETE' })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not revoke this invitation.'))
      setHouseholdVersion(version => version + 1)
    } catch (error) {
      setHouseholdError(error instanceof Error ? error.message : 'Could not revoke this invitation.')
    } finally {
      setHouseholdBusy(false)
    }
  }

  const removeHouseholdMember = async (member: HouseholdMember) => {
    setHouseholdBusy(true)
    setHouseholdError('')
    try {
      const response = await authFetch(`/api/v1/auth/household/members/${member.id}`, { method: 'DELETE' })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not remove this member.'))
      setHouseholdVersion(version => version + 1)
    } catch (error) {
      setHouseholdError(error instanceof Error ? error.message : 'Could not remove this member.')
    } finally {
      setHouseholdBusy(false)
    }
  }

  const providerPayload = () => ({
    name: providerDraft.name,
    type: providerDraft.type,
    url: providerDraft.url,
    username: providerDraft.type === 'xtream' ? providerDraft.username : null,
    password: providerDraft.type === 'xtream' ? providerDraft.password : null,
  })

  const updateProviderDraft = (changes: Partial<ProviderDraft>) => {
    setProviderDraft(current => ({ ...current, ...changes }))
    setProviderTest(null)
    setProviderError('')
    setProviderMessage('')
  }

  const providerRequest = async (url: string, init: RequestInit = {}) => {
    const headers = new Headers(init.headers)
    if (init.body) headers.set('Content-Type', 'application/json')
    return authFetch(url, { ...init, headers })
  }

  const navigateHome = (event?: MouseEvent<HTMLAnchorElement>) => {
    event?.preventDefault()
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    setAppPage('home')
    pushAppState('home')
  }

  const navigateSports = (event: MouseEvent<HTMLAnchorElement>) => {
    event.preventDefault()
    if (authScreen !== 'off' && authScreen !== 'authenticated') {
      setAppPage('home')
      pushAppState('home', selectedChannelId)
      accountEmailRef.current?.focus({ preventScroll: true })
      return
    }
    setSportsTeam('')
    setSportsSport('')
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    setAppPage('sports')
    pushAppState('sports')
  }

  const navigateLive = (event: MouseEvent<HTMLAnchorElement>) => {
    event.preventDefault()
    if (authScreen !== 'off' && authScreen !== 'authenticated') {
      setAppPage('home')
      pushAppState('home', selectedChannelId)
      accountEmailRef.current?.focus({ preventScroll: true })
      return
    }
    setAppPage('live')
    pushAppState('live', playingChannel?.id ?? null)
  }

  const navigateAccounts = (event: MouseEvent<HTMLAnchorElement>) => {
    event.preventDefault()
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    if (authScreen !== 'off' && authScreen !== 'authenticated') {
      setAppPage('home')
      pushAppState('home')
      accountEmailRef.current?.focus({ preventScroll: true })
      return
    }
    setAppPage('account')
    pushAppState('account')
  }

  const navigateNotifications = (event: MouseEvent<HTMLAnchorElement>) => {
    event.preventDefault()
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    if (authScreen !== 'off' && authScreen !== 'authenticated') {
      setAppPage('home')
      pushAppState('home')
      accountEmailRef.current?.focus({ preventScroll: true })
      return
    }
    setAppPage('notifications')
    pushAppState('notifications')
  }

  // Opens an action URL carried by a notification, e.g. "/sports" or
  // "/live?channel=3". Falls back to a full navigation for anything else.
  const openNotificationUrl = (actionUrl: string) => {
    const url = new URL(actionUrl, window.location.origin)
    if (url.pathname === '/live' || url.pathname === '/guide') {
      const channelId = url.searchParams.get('channel')
      const id = channelId !== null && /^\d+$/.test(channelId) ? Number(channelId) : null
      setPlayingChannel(null)
      setPlaybackRestoreError('')
      const page = url.pathname === '/guide' ? 'guide' : 'live'
      setAppPage(page)
      pushAppState(page, id)
      window.scrollTo({ top: 0, behavior: 'smooth' })
      return
    }
    if (url.pathname === '/sports') {
      setPlayingChannel(null)
      setPlaybackRestoreError('')
      setAppPage('sports')
      pushAppState('sports')
      window.scrollTo({ top: 0, behavior: 'smooth' })
      return
    }
    window.location.href = `${url.pathname}${url.search}${url.hash}`
  }

  const switchLiveView = (view: 'live' | 'guide') => {
    setAppPage(view)
    pushAppState(view, playingChannel?.id ?? null)
  }

  const syncProviders = async () => {
    if (providers.length === 0) return
    setSyncBusy(true)
    setSyncMessage('')
    setSyncError('')
    const outcomes = await Promise.allSettled(providers.map(async provider => {
      const response = await providerRequest(`/api/v1/providers/${provider.id}/sync`, { method: 'POST' })
      if (!response.ok) throw new Error(await getErrorMessage(response, `Could not sync ${provider.name}.`))
      return await response.json() as ProviderSync
    }))
    const completed = outcomes.flatMap(outcome => outcome.status === 'fulfilled' ? [outcome.value] : [])
    const failedCount = outcomes.length - completed.length
    if (completed.length > 0) {
      const completedById = new Map(completed.map(result => [result.providerId, result]))
      setProviders(current => current.map(provider => {
        const result = completedById.get(provider.id)
        return result ? { ...provider, lastSyncedAtUtc: result.syncedAtUtc, lastChannelCount: result.channelCount } : provider
      }))
      const total = completed.reduce((sum, result) => sum + result.channelCount, 0)
      setSyncMessage(`Synced ${total.toLocaleString()} channels from ${completed.length} provider${completed.length === 1 ? '' : 's'}.`)
      setChannelPageNumber(1)
      setChannelReloadVersion(version => version + 1)
    }
    if (failedCount > 0) setSyncError(`${failedCount} provider${failedCount === 1 ? '' : 's'} could not be synced. Check its connection on the Accounts page.`)
    setSyncBusy(false)
  }

  const clearChannelFilters = () => {
    setChannelSearch('')
    setChannelCategory('')
    setChannelProvider('')
    setChannelLanguage('')
    setChannelQuality('')
    setChannelPageNumber(1)
  }

  const playChannel = (channel: LiveChannel) => {
    setPlayingChannel(channel)
    setPlaybackRestoreError('')
    const page = appPage === 'guide' ? 'guide' : 'live'
    setAppPage(page)
    pushAppState(page, channel.id)
    window.scrollTo({ top: 0, behavior: 'smooth' })
    markChannelPlayed(channel)
  }

  const playSportsBroadcast = (broadcast: SportsBroadcast) => {
    playChannel({
      id: broadcast.channelId,
      providerId: broadcast.providerId,
      providerName: broadcast.providerName,
      name: broadcast.channelName,
      originalName: broadcast.channelName,
      logoUrl: broadcast.logoUrl,
      category: broadcast.category,
      language: broadcast.language,
      quality: broadcast.quality,
      country: null,
      channelNumber: null,
      epgChannelId: null,
      isFavorite: broadcast.isFavorite,
      lastSeenAtUtc: new Date().toISOString()
    })
  }

  const openCategory = (category: string) => {
    setChannelCategory(category)
    setChannelPageNumber(1)
    setAppPage('live')
    pushAppState('live', playingChannel?.id ?? null)
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const openTeam = (team: TeamSummary) => {
    setSportsTeam(team.name)
    setSportsSport('')
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    setAppPage('sports')
    pushAppState('sports')
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const updatePreferences = (updater: (current: UserPreferences) => UserPreferences) => {
    setUserPreferences(current => {
      const base = current.scope === preferenceScope ? current : readUserPreferences(preferenceScope)
      return { ...updater(base), scope: preferenceScope }
    })
  }

  const toggleFollowedTeam = (team: TeamSummary) => {
    updatePreferences(current => ({
      ...current,
      followedTeams: current.followedTeams.some(item => item.id === team.id)
        ? current.followedTeams.filter(item => item.id !== team.id)
        : [...current.followedTeams, team],
    }))
  }

  const toggleFollowedSport = (sport: string) => {
    updatePreferences(current => ({
      ...current,
      followedSports: current.followedSports.includes(sport)
        ? current.followedSports.filter(item => item !== sport)
        : [...current.followedSports, sport],
    }))
  }

  const openSport = (sport: string) => {
    setSportsTeam('')
    setSportsSport(sport)
    setPlayingChannel(null)
    setPlaybackRestoreError('')
    setAppPage('sports')
    pushAppState('sports')
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const openGuide = (channel: LiveChannel) => {
    setChannelSearch(channel.name)
    setChannelPageNumber(1)
    setAppPage('guide')
    pushAppState('guide', playingChannel?.id ?? null)
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const channelQueryKey = [channelSearch, channelCategory, channelProvider, channelLanguage, channelQuality].join('\u0000')

  const loadMoreGuideChannels = () => {
    if (appPage !== 'guide' || channelsLoading) return
    if (channelPage.items.length >= channelPage.totalCount) return
    if (guideRequestedLengthRef.current === channelPage.items.length) return
    guideRequestedLengthRef.current = channelPage.items.length
    setChannelPageNumber(channelPageNumber + 1)
  }

  const toggleFavoriteCategory = (category: string) => {
    updatePreferences(current => ({
      ...current,
      favoriteCategories: current.favoriteCategories.includes(category)
        ? current.favoriteCategories.filter(item => item !== category)
        : [...current.favoriteCategories, category],
    }))
  }

  const toggleFavoriteChannel = async (channel: LiveChannel) => {
    const response = await providerRequest(`/api/v1/channels/${channel.id}/favorite`, {
      method: 'PUT', body: JSON.stringify({ isFavorite: !channel.isFavorite }),
    })
    if (!response.ok) {
      setChannelsError(await getErrorMessage(response, 'Could not update this favorite.'))
      return
    }
    const result = await response.json() as { isFavorite: boolean }
    setChannelPage(current => ({ ...current, items: current.items.map(item => item.id === channel.id ? { ...item, isFavorite: result.isFavorite } : item) }))
    if (channelCategory === '__favorites' && !result.isFavorite) setChannelReloadVersion(version => version + 1)
  }

  const markChannelPlayed = async (channel: LiveChannel) => {
    try {
      await providerRequest(`/api/v1/channels/${channel.id}/played`, {
        method: 'PUT',
        body: JSON.stringify({ playedAt: new Date().toISOString() }),
      })
    } catch { /* Ignore errors updating watched status */ }
  }

  const testProvider = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setProviderBusy(true)
    setProviderError('')
    setProviderMessage('')
    setProviderTest(null)
    try {
      const response = await providerRequest('/api/v1/providers/test', { method: 'POST', body: JSON.stringify(providerPayload()) })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not connect to this provider.'))
      const result = await response.json() as ProviderTest
      setProviderTest(result)
      setProviderMessage(`Connection successful. Found ${result.channelCount} live channels.`)
    } catch (error) {
      setProviderError(error instanceof Error ? error.message : 'Could not connect to this provider.')
    } finally {
      setProviderBusy(false)
    }
  }

  const saveProvider = async () => {
    setProviderBusy(true)
    setProviderError('')
    try {
      const url = editingProviderId ? `/api/v1/providers/${editingProviderId}` : '/api/v1/providers'
      const response = await providerRequest(url, { method: editingProviderId ? 'PUT' : 'POST', body: JSON.stringify(providerPayload()) })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not save this provider.'))
      const saved = await response.json() as Provider
      setProviders(current => editingProviderId ? current.map(provider => provider.id === saved.id ? saved : provider) : [...current, saved].sort((a, b) => a.name.localeCompare(b.name)))
      setProviderDraft({ name: '', type: 'm3u', url: '', username: '', password: '' })
      setProviderTest(null)
      setEditingProviderId(null)
      setProviderFormOpen(false)
      setProviderMessage('Provider saved. Credentials are encrypted on this installation.')
    } catch (error) {
      setProviderError(error instanceof Error ? error.message : 'Could not save this provider.')
    } finally {
      setProviderBusy(false)
    }
  }

  const testSavedProvider = async (provider: Provider) => {
    setProviderError('')
    setProviderMessage('')
    setProviderBusy(true)
    try {
      const response = await providerRequest(`/api/v1/providers/${provider.id}/test`, { method: 'POST' })
      if (!response.ok) throw new Error(await getErrorMessage(response, 'Provider test failed.'))
      const result = await response.json() as ProviderTest
      setProviders(current => current.map(item => item.id === provider.id ? { ...item, lastTestedAtUtc: new Date().toISOString(), lastChannelCount: result.channelCount } : item))
      setProviderMessage(`${provider.name}: connection successful, ${result.channelCount} live channels found.`)
    } catch (error) {
      setProviderError(error instanceof Error ? error.message : 'Provider test failed.')
    } finally {
      setProviderBusy(false)
    }
  }

  const deleteProvider = async (provider: Provider) => {
    const response = await providerRequest(`/api/v1/providers/${provider.id}`, { method: 'DELETE' })
    if (response.ok) setProviders(current => current.filter(item => item.id !== provider.id))
    else setProviderError(await getErrorMessage(response, 'Could not remove this provider.'))
  }

  const editProvider = (provider: Provider) => {
    setEditingProviderId(provider.id)
    setProviderDraft({ name: provider.name, type: provider.type, url: '', username: '', password: '' })
    setProviderTest(null)
    setProviderError('')
    setProviderFormOpen(true)
  }

  const openSetup = () => {
    if (authScreen !== 'off' && authScreen !== 'authenticated') {
      setAppPage('home')
      pushAppState('home')
      accountEmailRef.current?.focus({ preventScroll: true })
      return
    }
    if (appPage !== 'account') {
      setAppPage('account')
      pushAppState('account')
    }
    // Household members can view shared providers but the owner manages them.
    if (!canManageProviders) return
    if (!providerFormOpen) {
      setProviderDraft({ name: '', type: 'm3u', url: '', username: '', password: '' })
      setEditingProviderId(null)
      setProviderError('')
      setProviderMessage('')
      setProviderTest(null)
      setProviderFormOpen(true)
    } else {
      providerSectionRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
      providerNameRef.current?.focus({ preventScroll: true })
    }
  }

  const closeProviderForm = () => {
    setProviderFormOpen(false)
    setEditingProviderId(null)
    setProviderError('')
    setProviderTest(null)
  }

  const authForm = authScreen === 'setup' || authScreen === 'register'
  const isSetup = authScreen === 'setup'
  const authTitle = authScreen === 'setup' ? 'Create your administrator account'
    : authScreen === 'register' ? 'Create an account'
    : authScreen === 'forgot' ? 'Reset your password'
    : authScreen === 'reset' ? 'Choose a new password'
    : authScreen === 'invite' ? 'Accept your invitation'
    : authScreen === 'verify' ? 'Verify your email'
    : authScreen === 'checking' ? 'Checking your session'
    : 'Sign in to Signal'
  const authIntro = authScreen === 'setup' ? (installation?.localRegistrationEnabled
      ? 'The first account becomes the administrator. Registration stays open, so more people can create their own accounts afterwards.'
      : 'The first account becomes the administrator. Local registration is currently disabled, so this first account is the only one that can sign up.')
    : authScreen === 'register' ? (installation?.emailVerificationRequired
      ? 'Your account is stored on this Signal installation. We will email you a link to verify your address.'
      : 'Your account is stored on this Signal installation.')
    : authScreen === 'forgot' ? 'Enter your email address and we will send you a link to reset your password.'
    : authScreen === 'reset' ? 'Enter a new password for your Signal account.'
    : authScreen === 'invite' ? "Choose a password to create your account. Your email is verified automatically, and you will share your household's TV providers while keeping your own favourites and history."
    : authScreen === 'verify' ? 'Confirming the verification link from your email.'
    : authScreen === 'checking' ? 'Restoring your saved session.'
    : 'Sign in to continue to your private installation.'
  const hour = new Date().getHours()
  const greeting = hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening'

  return (
    <main className="shell">
      <header className="topbar">
        <a className="brand" href="/" aria-label="Signal home"><span className="brand-mark">S</span><span>SIGNAL</span></a>
        <nav aria-label="Main navigation"><a className={appPage === 'home' ? 'active' : ''} href="#home" onClick={navigateHome}>Home</a><a className={appPage === 'sports' ? 'active' : ''} href="#sports" onClick={navigateSports}>Sports</a><a className={appPage === 'live' || appPage === 'guide' ? 'active' : ''} href="#live" onClick={navigateLive}>Live TV</a></nav>
        <div className="topbar-actions">
          {(apiState === 'connected' && (authScreen === 'off' || authScreen === 'authenticated')) && <a className={`notifications-link ${appPage === 'notifications' ? 'active' : ''}`} href="#notifications" onClick={navigateNotifications} aria-label={unreadCount > 0 ? `Notifications, ${unreadCount} unread` : 'Notifications'} title="Notifications">
            <BellIcon filled={unreadCount > 0} />
            {unreadCount > 0 && <span className="notifications-badge">{unreadCount > 9 ? '9+' : unreadCount}</span>}
          </a>}
          <a className={`account-link ${appPage === 'account' ? 'active' : ''}`} href="#account" onClick={navigateAccounts} aria-label="Your account, household and providers">
            <span className="account-link-mark" aria-hidden="true">{(signedInAs || 'S').charAt(0).toUpperCase()}</span>
            <span className="account-link-text">Accounts</span>
          </a>
        </div>
      </header>
      {appPage === 'home' && <>
        {providers.length > 0 && (authScreen === 'off' || authScreen === 'authenticated')
          ? <section className="home-bar" id="home" aria-label="Home">
            <div className="home-bar-copy">
              <p className="home-bar-eyebrow"><span className="live-dot" /> YOUR SIGNAL</p>
              <h1>{greeting}</h1>
            </div>
            <div className="home-bar-actions">
              <button type="button" className="home-bar-primary" onClick={() => openCategory('')}>Live TV</button>
              <button type="button" className="home-bar-ghost" onClick={() => { setSportsTeam(''); setSportsSport(''); setPlayingChannel(null); setPlaybackRestoreError(''); setAppPage('sports'); pushAppState('sports') }}>Sports</button>
              <button type="button" className="home-bar-ghost" onClick={() => void syncProviders()} disabled={syncBusy}>{syncBusy ? 'Syncing…' : 'Sync channels'}</button>
            </div>
          </section>
          : <section className="hero" id="home">
            <div className="hero-copy">
              <p className="eyebrow"><span className="live-dot" /> YOUR IPTV, IN FOCUS</p>
              <h1>Find the game.<br /><span>Choose your view.</span></h1>
              <p className="intro">Bring your channels together and find every broadcast for the fixtures you follow.</p>
              <button className="primary-button hero-cta" type="button" onClick={openSetup}>
                {authScreen === 'setup' ? 'Create your admin account'
                  : authScreen === 'login' ? 'Sign in to Signal'
                  : authScreen === 'register' ? 'Create your account'
                  : authScreen === 'forgot' ? 'Reset your password'
                  : authScreen === 'reset' ? 'Choose a new password'
                  : authScreen === 'verify' ? 'Verify your email'
                  : authScreen === 'invite' ? 'Accept your invitation'
                  : authScreen === 'checking' ? 'Checking your session'
                  : providerFormOpen ? 'Continue provider setup' : 'Set up a provider'}
              </button>
            </div>
            <div className="match-panel" aria-label="Sports discovery preview">
              <div className="panel-top"><span className="live-label"><i /> LIVE NOW</span><span className="panel-date">TONIGHT · 20:00</span></div>
              <div className="matchup"><div className="team"><span className="team-badge red">M</span><span>Manchester<br />United</span></div><span className="versus">VS</span><div className="team away"><span className="team-badge blue">C</span><span>Chelsea</span></div></div>
              <div className="broadcast"><span className="broadcast-icon">▶</span><span><strong>Broadcasts appear here</strong><small>Connect a provider to explore channels</small></span><span className="broadcast-count">—</span></div>
            </div>
            <div className="hero-glow" />
          </section>}
        {providers.length > 0 && (authScreen === 'off' || authScreen === 'authenticated') && <HomeDashboard
        favoriteCategories={favoriteCategories}
        followedTeams={followedTeams}
        followedSports={followedSports}
        reloadVersion={channelReloadVersion}
        syncing={syncBusy}
        onPlay={channel => playChannel(channel)}
        onOpenCategory={openCategory}
        onOpenTeam={openTeam}
        onOpenSport={openSport}
        onToggleFollow={toggleFollowedTeam}
        onToggleSport={toggleFollowedSport}
        onSync={() => void syncProviders()}
      />}
      </>}
      {authScreen !== 'off' && authScreen !== 'authenticated' && <section className="connection">
        <div className="auth-card">
          <div className="auth-heading">
            <p className="eyebrow">{isSetup ? 'FIRST-RUN SETUP' : authScreen === 'forgot' ? 'ACCOUNT RECOVERY' : authScreen === 'reset' ? 'PASSWORD RESET' : authScreen === 'verify' ? 'EMAIL VERIFICATION' : authScreen === 'invite' ? 'HOUSEHOLD INVITATION' : 'LOCAL ACCOUNT'}</p>
            <h2>{authTitle}</h2>
            <p>{authIntro}</p>
          </div>
          {authScreen === 'checking' && <p className="auth-message" role="status">Checking your session…</p>}
          {authScreen === 'verify' && <p className="auth-message" role="status">Verifying your email address…</p>}
          {authForm && <form className="auth-form" onSubmit={register}>
            <label>Email<input ref={accountEmailRef} id="account-email" autoComplete="email" type="email" required value={email} onChange={event => setEmail(event.target.value)} /></label>
            <label>Password<input autoComplete="new-password" type="password" required minLength={12} value={password} onChange={event => setPassword(event.target.value)} /><small>12+ characters with uppercase, lowercase, number, and symbol.</small></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Creating…' : isSetup ? 'Create admin account' : 'Create account'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'login' && <form className="auth-form" onSubmit={login}>
            <label>Email<input ref={accountEmailRef} id="account-email" autoComplete="username" type="email" required value={email} onChange={event => setEmail(event.target.value)} /></label>
            <label>Password<input autoComplete="current-password" type="password" required value={password} onChange={event => setPassword(event.target.value)} /></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Signing in…' : 'Sign in'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'forgot' && <form className="auth-form" onSubmit={forgotPassword}>
            <label>Email<input ref={accountEmailRef} id="account-email" autoComplete="email" type="email" required value={email} onChange={event => setEmail(event.target.value)} /></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Sending…' : 'Send reset link'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'reset' && <form className="auth-form" onSubmit={resetPassword}>
            <label>Email<input id="reset-email" type="email" readOnly value={authLink?.email ?? email} /></label>
            <label>New password<input autoComplete="new-password" type="password" required minLength={12} value={password} onChange={event => setPassword(event.target.value)} /><small>12+ characters with uppercase, lowercase, number, and symbol.</small></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Updating…' : 'Update password'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'invite' && <form className="auth-form" onSubmit={acceptInvite}>
            <label>Email<input id="invite-email" type="email" readOnly value={authLink?.email ?? email} /></label>
            <label>Password<input autoComplete="new-password" type="password" required minLength={12} value={password} onChange={event => setPassword(event.target.value)} /><small>12+ characters with uppercase, lowercase, number, and symbol.</small></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Joining…' : 'Join Signal'} <span aria-hidden="true">→</span></button>
          </form>}
          {authError && <p className="auth-error" role="alert">{authError}</p>}
          {authMessage && <p className="auth-message" role="status">{authMessage}</p>}
          <div className="auth-links">
            {authScreen === 'login' && installation?.localRegistrationEnabled && <button type="button" className="text-button" onClick={() => { setAuthError(''); setAuthMessage(''); setPassword(''); setAuthScreen('register') }}>Create a local account</button>}
            {authScreen === 'login' && <button type="button" className="text-button" onClick={() => { setAuthError(''); setAuthMessage(''); setPassword(''); setAuthScreen('forgot') }}>Forgot password?</button>}
            {authScreen === 'login' && needsVerification && <button type="button" className="text-button" disabled={authBusy} onClick={() => void resendVerification()}>Resend verification email</button>}
            {authForm && <button type="button" className="text-button" onClick={() => { setAuthError(''); setAuthMessage(''); setPassword(''); setAuthScreen('login') }}>{isSetup ? 'Already have an account? Sign in' : 'Back to sign in'}</button>}
            {(authScreen === 'forgot' || authScreen === 'reset') && <button type="button" className="text-button" onClick={() => { clearAuthLinkFromUrl(); setAuthLink(null); setAuthError(''); setAuthMessage(''); setPassword(''); setAuthScreen('login') }}>Back to sign in</button>}
          </div>
        </div>
      </section>}
      {appPage === 'account' && (authScreen === 'off' || authScreen === 'authenticated') && <section className="account-page" aria-label="Account">
        {authScreen === 'authenticated' && <div className="account-panel">
          <div className="account-panel-heading"><div><p className="eyebrow">YOUR ACCOUNT</p><h2>Your profile</h2></div></div>
          <p className="account-panel-note">Signed in as <strong>{signedInAs}</strong>{isAdmin ? ' with installation admin access.' : '.'} Your favourites and watched history are saved to this account.</p>
          <div className="account-panel-actions"><button type="button" className="secondary-button" onClick={() => void logout()}>Sign out</button></div>
        </div>}
        <NotificationSettings />
        {authScreen === 'authenticated' && <div className="account-panel">
          <div className="account-panel-heading"><div><p className="eyebrow">HOUSEHOLD</p><h2>Household members</h2></div></div>
          <p className="account-panel-note">Invite someone to share your TV providers. They get their own favourites and history, while the provider connection is managed for everyone by the household owner.</p>
          {householdLoading && <p className="auth-message" role="status">Loading household…</p>}
          {householdError && <p className="auth-error" role="alert">{householdError}</p>}
          {household && <>
            {household.members.length > 0 && <ul className="household-list">
              {household.members.map(member => <li key={member.id}>
                <span>{member.email ?? 'Unknown email'}</span>
                {member.isOwner ? <span className="household-badge">Owner</span>
                  : <button type="button" className="text-button remove-provider" disabled={householdBusy} onClick={() => void removeHouseholdMember(member)}>Remove</button>}
              </li>)}
            </ul>}
            {household.invites.length > 0 && <ul className="household-list household-invites">
              {household.invites.map(invite => <li key={invite.id}>
                <span>{invite.email}</span>
                <small>Invited · link expires {new Date(invite.expiresAtUtc).toLocaleDateString()}</small>
                <button type="button" className="text-button" disabled={householdBusy} onClick={() => void revokeHouseholdInvite(invite)}>Revoke</button>
              </li>)}
            </ul>}
          </>}
          {isHouseholdOwner && <>
            <form className="account-inline-form" onSubmit={sendHouseholdInvite}>
              <label>Invite by email<input type="email" required value={inviteEmail} onChange={event => setInviteEmail(event.target.value)} placeholder="partner@example.com" /></label>
              <button type="submit" className="primary-button" disabled={householdBusy}>{householdBusy ? 'Sending…' : 'Send invite'} <span aria-hidden="true">→</span></button>
            </form>
            {householdMessage && <p className="auth-message" role="status">{householdMessage}</p>}
          </>}
        </div>}
        <div className="account-panel" ref={providerSectionRef}>
          <div className="provider-section-heading">
            <div><p className="eyebrow">YOUR INSTALLATION</p><h2>Your TV providers</h2><p className="provider-section-description">{canManageProviders ? 'Connect an M3U playlist or Xtream account to bring your channels into Signal.' : 'These providers are shared with your household. Your household owner manages the connection.'}</p></div>
            <div className="provider-heading-actions"><span className={`api-status ${apiState}`}><i />{apiState === 'connected' ? 'API connected' : apiState === 'loading' ? 'Connecting…' : 'API unavailable'}</span>{canManageProviders && <button className={providerFormOpen ? 'provider-cancel-button' : 'provider-add-button'} type="button" onClick={providerFormOpen ? closeProviderForm : openSetup}>{providerFormOpen ? 'Cancel' : 'Add provider'}</button>}</div>
          </div>
          <div className="provider-workspace">
            {providers.map(provider => <article className="provider-row" key={provider.id}>
              <span className="provider-type">{provider.type.toUpperCase()}</span><div className="provider-details"><strong>{provider.name}</strong><small>{provider.lastTestedAtUtc ? `${provider.lastChannelCount ?? 0} channels · tested ${new Date(provider.lastTestedAtUtc).toLocaleString()}` : 'Not tested yet'}</small></div>
              <button type="button" className="text-button" disabled={providerBusy} onClick={() => void testSavedProvider(provider)}>Test</button>
              {canManageProviders && <><button type="button" className="text-button" onClick={() => editProvider(provider)}>Edit</button>
                <button type="button" className="text-button remove-provider" onClick={() => void deleteProvider(provider)}>Remove</button></>}
            </article>)}
            {!providerFormOpen && providers.length === 0 && <div className="provider-empty-state"><strong>No providers connected</strong><span>{canManageProviders ? 'Choose "Add provider" to test a playlist or Xtream account.' : 'Ask your household owner to connect a provider.'}</span></div>}
            {providerFormOpen && <form className="provider-form" onSubmit={testProvider}>
              <div className="provider-form-heading"><div><p className="eyebrow">{editingProviderId ? 'EDIT PROVIDER' : 'NEW PROVIDER'}</p><h3>{editingProviderId ? 'Update connection' : 'Connect your IPTV'}</h3></div></div>
              <div className="provider-fields">
                <label>Provider name<input ref={providerNameRef} required maxLength={100} value={providerDraft.name} onChange={event => updateProviderDraft({ name: event.target.value })} placeholder="Living room IPTV" /></label>
                <fieldset className="provider-type-field"><legend>Connection type</legend><div className="provider-type-options"><button type="button" className={providerDraft.type === 'm3u' ? 'selected' : ''} aria-pressed={providerDraft.type === 'm3u'} onClick={() => updateProviderDraft({ type: 'm3u', url: '', username: '', password: '' })}>M3U playlist</button><button type="button" className={providerDraft.type === 'xtream' ? 'selected' : ''} aria-pressed={providerDraft.type === 'xtream'} onClick={() => updateProviderDraft({ type: 'xtream', url: '', username: '', password: '' })}>Xtream</button></div></fieldset>
                <label className="provider-url-field">{providerDraft.type === 'm3u' ? 'Playlist URL' : 'Server URL'}<input required type="url" value={providerDraft.url} onChange={event => updateProviderDraft({ url: event.target.value })} placeholder={providerDraft.type === 'm3u' ? 'https://provider.example/playlist.m3u' : 'https://provider.example:8443'} /></label>
                {providerDraft.type === 'xtream' && <><label>Username<input required autoComplete="username" value={providerDraft.username} onChange={event => updateProviderDraft({ username: event.target.value })} /></label><label>Password<input required autoComplete="new-password" type="password" value={providerDraft.password} onChange={event => updateProviderDraft({ password: event.target.value })} /></label></>}
              </div>
              {editingProviderId && <small className="credential-note">Enter the full connection details again. Saved credentials are never shown.</small>}
              <div className="provider-actions"><button className="secondary-button" type="submit" disabled={providerBusy}>{providerBusy ? 'Testing…' : 'Test connection'}</button><button className="primary-button" type="button" disabled={providerBusy || !providerTest} onClick={() => void saveProvider()}>{providerBusy ? 'Saving…' : editingProviderId ? 'Save changes' : 'Save provider'}</button></div>
              {providerTest && <div className="provider-preview"><strong>{providerTest.channelCount} live channels found</strong><ul>{providerTest.channels.slice(0, 5).map((channel, index) => <li key={`${channel.name}-${index}`}><span>{channel.name}</span><small>{channel.category ?? 'Uncategorised'}</small></li>)}</ul></div>}
              {providerError && <p className="auth-error" role="alert">{providerError}</p>}
              {providerMessage && !providerTest && <p className="auth-message" role="status">{providerMessage}</p>}
            </form>}
            {!providerFormOpen && <>{providerError && <p className="auth-error" role="alert">{providerError}</p>}{providerMessage && <p className="auth-message" role="status">{providerMessage}</p>}</>}
          </div>
        </div>
        {authScreen === 'authenticated' && <div className="account-panel account-danger-panel">
          <div className="account-panel-heading"><div><p className="eyebrow">DANGER ZONE</p><h2>Delete my details</h2></div></div>
          <p className="account-panel-note">Deletes your account, your providers, favourites and watched history. Household members you invited are detached from the household.</p>
          <form className="account-delete-form" onSubmit={deleteAccount}>
            <label>Confirm your password<input autoComplete="current-password" type="password" required value={deletePassword} onChange={event => setDeletePassword(event.target.value)} /></label>
            <label className="account-checkbox"><input type="checkbox" checked={deleteConfirm} onChange={event => setDeleteConfirm(event.target.checked)} /><span>I understand my details will be deleted.</span></label>
            <div className="account-panel-actions"><button type="submit" className="danger-button" disabled={deleteBusy || !deleteConfirm}>{deleteBusy ? 'Deleting…' : 'Delete my details'} <span aria-hidden="true">→</span></button></div>
          </form>
          {deleteError && <p className="auth-error" role="alert">{deleteError}</p>}
        </div>}
      </section>}
      {appPage === 'sports' && <SportPage key={`${preferenceScope ?? ''}\u0000${sportsTeam}\u0000${sportsSport}`} isAdmin={isAdmin} storageScope={preferenceScope} favoriteCategories={favoriteCategories} onPlay={playSportsBroadcast} followedTeams={followedTeams} onToggleFollow={toggleFollowedTeam} followedSports={followedSports} onToggleSport={toggleFollowedSport} initialTeam={sportsTeam} initialSport={sportsSport} />}
      {appPage === 'notifications' && <NotificationsPage onOpen={openNotificationUrl} />}
      {(appPage === 'live' || appPage === 'guide') && <section className="live-page" aria-label={appPage === 'guide' ? 'Guide' : 'Live TV'}>
        {playingChannel && <ChannelPlayer key={playingChannel.id} channel={playingChannel} onClose={() => { setPlayingChannel(null); setPlaybackRestoreError(''); updateAppUrl(appPage); markChannelPlayed(playingChannel) }} />}
        <div className="live-filters" aria-label="Filter channels">
          <label className="live-search">Search channels<input type="search" placeholder="Name or channel number" value={channelSearch} onChange={event => { setChannelSearch(event.target.value); setChannelPageNumber(1) }} /></label>
          <SmartDropdown label="Category" value={channelCategory} placeholder="All categories" options={[{ value: '__favorites', label: '★ Favourites' }, ...[...channelPage.categories].sort((a, b) => Number(favoriteCategories.includes(b)) - Number(favoriteCategories.includes(a)) || a.localeCompare(b)).map(value => ({ value, label: value }))]} favoriteValues={favoriteCategories} onToggleFavorite={toggleFavoriteCategory} onChange={value => { setChannelCategory(value); setChannelPageNumber(1) }} />
          {providers.length > 1 && <SmartDropdown label="Provider" value={channelProvider} placeholder="All providers" options={providers.map(item => ({ value: String(item.id), label: item.name }))} onChange={value => { setChannelProvider(value); setChannelPageNumber(1) }} />}
          <SmartDropdown label="Language" value={channelLanguage} placeholder="All languages" options={channelPage.languages.map(value => ({ value, label: value }))} onChange={value => { setChannelLanguage(value); setChannelPageNumber(1) }} />
          <SmartDropdown label="Quality" value={channelQuality} placeholder="Any quality" options={channelPage.qualities.map(value => ({ value, label: value }))} onChange={value => { setChannelQuality(value); setChannelPageNumber(1) }} />
          <div className="live-filters-actions">
            <button type="button" className="sync-channels" onClick={() => void syncProviders()} disabled={syncBusy || providers.length === 0} aria-label="Sync channels" title="Sync channels">{syncBusy ? 'Syncing…' : 'Sync'} <span aria-hidden="true">↻</span></button>
            <button type="button" className="clear-filters" onClick={clearChannelFilters} disabled={!channelSearch && !channelCategory && !channelProvider && !channelLanguage && !channelQuality}>Clear filters</button>
            <div className="view-switch" role="group" aria-label="Channel view">
              <button type="button" className={appPage === 'live' ? 'active' : ''} aria-pressed={appPage === 'live'} aria-label="List view" title="List view" onClick={() => switchLiveView('live')}><ListIcon /></button>
              <button type="button" className={appPage === 'guide' ? 'active' : ''} aria-pressed={appPage === 'guide'} aria-label="Guide view" title="Guide view" onClick={() => switchLiveView('guide')}><GuideIcon /></button>
            </div>
          </div>
        </div>
        {syncMessage && <p className="live-notice" role="status">{syncMessage}</p>}{syncError && <p className="live-error" role="alert">{syncError}</p>}{channelsError && <p className="live-error" role="alert">{channelsError}</p>}{playbackRestoreError && <p className="live-error" role="alert">{playbackRestoreError}</p>}
        {channelsLoading && channelPage.items.length === 0 && <p className="live-loading" role="status">Loading channels…</p>}
        {!channelsLoading && channelPage.totalCount === 0 && <div className="live-empty"><strong>{providers.length ? 'No channels synced yet' : 'Connect a provider to get started'}</strong><p>{providers.length ? 'Sync your provider to load its channel list.' : 'Add an M3U playlist or Xtream account to build your channel library.'}</p>{providers.length ? <button className="primary-button" type="button" onClick={() => void syncProviders()} disabled={syncBusy}>{syncBusy ? 'Syncing…' : 'Sync channels'}</button> : <button type="button" className="secondary-button" onClick={openSetup}>Go to setup</button>}</div>}
        {channelPage.items.length > 0 && <>
          {appPage === 'guide'
            ? <ProgrammeGuideGrid channels={channelPage.items} resetKey={channelQueryKey} hasMore={channelPage.items.length < channelPage.totalCount} loadingMore={channelsLoading} onLoadMore={loadMoreGuideChannels} onPlay={playChannel} />
            : <VirtualChannelGrid channels={channelPage.items} onToggleFavorite={channel => void toggleFavoriteChannel(channel)} onPlay={playChannel} onGuide={openGuide} />}
          {appPage === 'live' && channelPage.totalCount > channelPage.pageSize && <NumberedPagination page={channelPage.page} pageCount={Math.ceil(channelPage.totalCount / channelPage.pageSize)} totalCount={channelPage.totalCount} pageSize={channelPage.pageSize} onChange={setChannelPageNumber} />}
        </>}
      </section>}
      <footer><span>Signal · Self-hosted IPTV discovery</span><span>{installation?.authenticationEnabled ? 'Authentication enabled' : 'Private local installation'}</span></footer>
    </main>
  )
}

type ApiErrorBody = {
  detail?: string
  error?: string
  title?: string
  errors?: Record<string, string[] | string>
}

async function getErrorMessage(response: Response, fallback: string) {
  const body = await response.json().catch(() => null) as ApiErrorBody | null
  if (!body) return fallback
  const validationMessages = body.errors
    ? [...new Set(Object.values(body.errors).flatMap(value => Array.isArray(value) ? value : [value]).filter(Boolean))]
    : []
  if (validationMessages.length > 0) return validationMessages.join(' ')
  return body.detail ?? body.error ?? body.title ?? fallback
}

type SmartOption = { value: string; label: string }
function SmartDropdown({
  label, value, placeholder, options, onChange, favoriteValues = [], onToggleFavorite,
}: {
  label: string; value: string; placeholder: string; options: SmartOption[]; onChange: (value: string) => void;
  favoriteValues?: string[]; onToggleFavorite?: (value: string) => void;
}) {
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [optionsScrollTop, setOptionsScrollTop] = useState(0)
  const rootRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!open) return
    const close = (event: PointerEvent) => { if (!rootRef.current?.contains(event.target as Node)) setOpen(false) }
    const key = (event: KeyboardEvent) => { if (event.key === 'Escape') setOpen(false) }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    return () => { document.removeEventListener('pointerdown', close); document.removeEventListener('keydown', key) }
  }, [open])
  const selected = options.find(option => option.value === value)
  const visible = options.filter(option => matchesSearch(option.label, query))
  const listedOptions = query === '' ? [{ value: '', label: placeholder }, ...visible] : visible
  const optionHeight = 36
  const firstOption = Math.max(0, Math.floor(optionsScrollTop / optionHeight) - 1)
  const lastOption = Math.min(listedOptions.length, Math.ceil((optionsScrollTop + 278) / optionHeight) + 1)
  return <div className="smart-dropdown" ref={rootRef}>
    <span className="smart-label">{label}</span>
    <button type="button" className="smart-trigger" aria-haspopup="listbox" aria-expanded={open} onClick={() => { setOpen(current => !current); setQuery('') }}>
      <span>{selected?.label ?? placeholder}</span><span className="smart-chevron" aria-hidden="true">⌄</span>
    </button>
    {open && <div className="smart-menu">
      <input autoFocus type="search" className="smart-search" aria-label={`Search ${label.toLowerCase()} options`} placeholder={`Find ${label.toLowerCase()}…`} value={query} onChange={event => { setQuery(event.target.value); setOptionsScrollTop(0) }} />
      <div className="smart-options" role="listbox" aria-label={label} onScroll={event => setOptionsScrollTop(event.currentTarget.scrollTop)}>
        {listedOptions.length > 0 ? <div className="smart-options-space" style={{ height: listedOptions.length * optionHeight }}>
          {listedOptions.slice(firstOption, lastOption).map((option, index) => <div className="smart-option-row" key={option.value} style={{ top: (firstOption + index) * optionHeight }}>
            <button type="button" role="option" aria-selected={value === option.value} onClick={() => { onChange(option.value); setOpen(false) }}>{option.label}</button>
            {onToggleFavorite && option.value !== '' && option.value !== '__favorites' && <button type="button" className={`option-star ${favoriteValues.includes(option.value) ? 'selected' : ''}`} aria-label={`${favoriteValues.includes(option.value) ? 'Unfavorite' : 'Favorite'} category ${option.label}`} aria-pressed={favoriteValues.includes(option.value)} onClick={() => onToggleFavorite(option.value)}>{favoriteValues.includes(option.value) ? '★' : '☆'}</button>}
          </div>)}
        </div> : <p className="smart-no-options">No matching options</p>}
      </div>
    </div>}
  </div>
}

function matchesSearch(text: string, query: string) {
  const normalize = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '')
    .replace(/ı/g, 'i').replace(/ß/g, 's').toLocaleLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim()
  const terms = normalize(query).split(/\s+/).filter(Boolean)
  const candidate = normalize(text)
  return terms.every(term => candidate.includes(term))
}

function NumberedPagination({ page, pageCount, totalCount, pageSize, onChange }: { page: number; pageCount: number; totalCount: number; pageSize: number; onChange: (page: number) => void }) {
  const pages = Array.from(new Set([1, pageCount, page - 2, page - 1, page, page + 1, page + 2].filter(value => value >= 1 && value <= pageCount))).sort((a, b) => a - b)
  return <nav className="channel-pagination" aria-label="Channel pages">
    <span>{(page - 1) * pageSize + 1}–{Math.min(page * pageSize, totalCount)} of {totalCount}</span>
    <div className="page-buttons"><button type="button" className="page-step" disabled={page <= 1} onClick={() => onChange(page - 1)}>Previous</button>
      {pages.map((value, index) => <Fragment key={value}>{index > 0 && value - pages[index - 1] > 1 && <span className="page-ellipsis">…</span>}<button type="button" className={`page-number ${value === page ? 'selected' : ''}`} aria-current={value === page ? 'page' : undefined} onClick={() => onChange(value)}>{value}</button></Fragment>)}
      <button type="button" className="page-step" disabled={page >= pageCount} onClick={() => onChange(page + 1)}>Next</button></div>
  </nav>
}

function VirtualChannelGrid({ channels, onToggleFavorite, onPlay, onGuide }: { channels: LiveChannel[]; onToggleFavorite: (channel: LiveChannel) => void; onPlay: (channel: LiveChannel) => void; onGuide: (channel: LiveChannel) => void }) {
  const viewportRef = useRef<HTMLDivElement>(null)
  const [scrollTop, setScrollTop] = useState(0)
  const [viewportHeight, setViewportHeight] = useState(560)
  const columns = 1
  // Reset only when the set of channels changes (filters/pages/sync), not when
  // a favourite toggle rebuilds the array with the same channels.
  const channelSignature = channels.map(channel => channel.id).join(',')
  useEffect(() => {
    setScrollTop(0)
    if (viewportRef.current) viewportRef.current.scrollTop = 0
  }, [channelSignature])
  useEffect(() => {
    const element = viewportRef.current
    if (!element) return
    const resize = () => {
      setViewportHeight(element.clientHeight)
    }
    resize()
    const observer = new ResizeObserver(resize)
    observer.observe(element)
    return () => observer.disconnect()
  }, [])
  const rowHeight = 72
  const rowCount = Math.ceil(channels.length / columns)
  const firstRow = Math.max(0, Math.floor(scrollTop / rowHeight) - 1)
  const lastRow = Math.min(rowCount, Math.ceil((scrollTop + viewportHeight) / rowHeight) + 1)
  const rows = Array.from({ length: Math.max(0, lastRow - firstRow) }, (_, index) => firstRow + index)
  return <div className="channel-viewport" ref={viewportRef} onScroll={event => setScrollTop(event.currentTarget.scrollTop)} aria-label="Channel results">
    <div className="channel-virtual-space" style={{ height: rowCount * rowHeight }}>
      {rows.map(row => <div className="channel-virtual-row" key={row} style={{ top: row * rowHeight, gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))` }}>
        {channels.slice(row * columns, (row + 1) * columns).map(channel => <article className="channel-card" key={channel.id}>
          <button type="button" className={`channel-favorite ${channel.isFavorite ? 'selected' : ''}`} aria-label={`${channel.isFavorite ? 'Remove' : 'Add'} ${channel.name} ${channel.isFavorite ? 'from' : 'to'} favourites`} aria-pressed={channel.isFavorite} onClick={() => onToggleFavorite(channel)}>{channel.isFavorite ? '★' : '☆'}</button>
          <div className="channel-main"><div className="channel-logo">{channel.logoUrl ? <img src={channel.logoUrl} alt="" loading="lazy" onError={event => { event.currentTarget.style.display = 'none' }} /> : <span>{channel.name.trim().charAt(0).toUpperCase() || 'TV'}</span>}</div><div className="channel-info"><small>{channel.channelNumber || channel.category || 'LIVE CHANNEL'}</small><h2>{channel.name}</h2><span>{channel.providerName}</span></div></div>
          <div className="channel-tags">{channel.category && <span>{channel.category}</span>}{channel.quality && <span>{channel.quality}</span>}{channel.language && <span>{channel.language}</span>}</div>
          <div className="channel-actions"><button type="button" className="channel-guide" onClick={() => onGuide(channel)} aria-label={`View guide for ${channel.name}`}>Guide</button><button type="button" className="channel-play" onClick={() => onPlay(channel)} aria-label={`Play ${channel.name}`}><span aria-hidden="true">▶</span> Play</button></div>
        </article>)}
      </div>)}
    </div>
  </div>
}

function formatCompatMessage(status: AudioCompatStatus): string {
  const source = audioCodecLabel(status.sourceCodec)
  const target = status.targetCodec || 'a compatible codec'
  const ahead = status.bufferedAhead >= 1 ? ` · ${Math.floor(status.bufferedAhead)}s buffered` : ''
  switch (status.phase) {
    case 'preparing':
      return `Compatibility audio: converting ${source} to ${target} in your browser. Video is passed through unchanged.`
    case 'buffering':
      return `Compatibility audio: ${source} → ${target}${ahead}. Building a converted audio buffer…`
    case 'playing':
      return `Compatibility audio: ${source} → ${target}${ahead}. Audio is decoded and re-encoded in your browser; video is unchanged.`
    case 'failed':
      return status.detail ? `Compatibility audio failed: ${status.detail}` : 'Compatibility audio failed.'
  }
}

function ChannelPlayer({ channel, onClose }: { channel: LiveChannel; onClose: () => void }) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const playerRef = useRef<HTMLElement>(null)
  const volumeRef = useRef<HTMLInputElement>(null)
  const liveEdgeRef = useRef<(() => number | null) | null>(null)
  const [loading, setLoading] = useState(true)
  const [buffering, setBuffering] = useState(false)
  const [playing, setPlaying] = useState(false)
  const [currentTime, setCurrentTime] = useState(0)
  const [duration, setDuration] = useState(Number.POSITIVE_INFINITY)
  const [liveBehind, setLiveBehind] = useState(0)
  const [fullscreen, setFullscreen] = useState(false)
  const [pseudoFullscreen, setPseudoFullscreen] = useState(false)
  const [error, setError] = useState('')
  const [warning, setWarning] = useState('')
  const [compat, setCompat] = useState<{ phase: AudioCompatStatus['phase']; message: string } | null>(null)
  const [compatOffered, setCompatOffered] = useState(false)
  const [transcodeEnabled, setTranscodeEnabled] = useState<boolean>(() => {
    try {
      const stored = localStorage.getItem('signal.playerTranscode')
      return stored !== null ? JSON.parse(stored) as boolean : true
    } catch { return true }
  })
  const [theatre, setTheatre] = useState<boolean>(() => {
    try {
      const stored = localStorage.getItem('signal.playerTheatreMode')
      return stored !== null ? JSON.parse(stored) as boolean : false
    } catch { return false }
  })
  const [volumePreference, setVolumePreference] = useState<number>(() => {
    try {
      const stored = localStorage.getItem('signal.playerVolume')
      return stored !== null ? JSON.parse(stored) as number : 1
    } catch { return 1 }
  })
  const [volume, setVolume] = useState<number>(() => {
    // Try to restore previous session volume, but start with preference on new channels
    try {
      const stored = localStorage.getItem('signal.playerVolume')
      return stored !== null ? JSON.parse(stored) as number : volumePreference
    } catch { return volumePreference }
  })
  const [muted, setMuted] = useState(() => {
    try {
      const stored = localStorage.getItem('signal.playerVolume')
      return stored !== null && (JSON.parse(stored) as number) === 0
    } catch { return false }
  })
  const [controlsVisible, setControlsVisible] = useState(true)
  useEffect(() => {
    try { localStorage.setItem('signal.playerTheatreMode', JSON.stringify(theatre)) } catch { /* ignore */ }
  }, [theatre])
  useEffect(() => {
    try { localStorage.setItem('signal.playerTranscode', JSON.stringify(transcodeEnabled)) } catch { /* ignore */ }
  }, [transcodeEnabled])
  useEffect(() => {
    try { localStorage.setItem('signal.playerVolume', JSON.stringify(volumePreference)) } catch { /* ignore */ }
  }, [volumePreference])
  // The slider stores a perceptual level while the video element uses a cubic
  // mapping of it. Apply the level on mount as well as on change — otherwise
  // the saved preference is never pushed to the element and every channel
  // loads at the browser's default full volume.
  useEffect(() => {
    const video = videoRef.current
    if (!video) return
    video.volume = Math.pow(volume, 3)
    video.muted = volume === 0
  }, [volume])
  const hideTimerRef = useRef<number | undefined>(undefined)
  const showControls = () => {
    setControlsVisible(true)
    window.clearTimeout(hideTimerRef.current)
    hideTimerRef.current = window.setTimeout(() => setControlsVisible(false), 2800)
  }
  const toggleControls = () => {
    if (controlsVisible) {
      window.clearTimeout(hideTimerRef.current)
      setControlsVisible(false)
    } else {
      showControls()
    }
  }
  useEffect(() => {
    if (!playing) {
      window.clearTimeout(hideTimerRef.current)
      setControlsVisible(true)
    }
  }, [playing])
  useEffect(() => () => window.clearTimeout(hideTimerRef.current), [])
  useEffect(() => {
    const sync = () => {
      const active = Boolean(document.fullscreenElement)
      setFullscreen(active)
      if (active) setPseudoFullscreen(false)
      showControls()
    }
    document.addEventListener('fullscreenchange', sync)
    return () => document.removeEventListener('fullscreenchange', sync)
  }, [])
  useEffect(() => {
    if (!pseudoFullscreen) return
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setPseudoFullscreen(false)
    }
    const previousOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    window.addEventListener('keydown', onKeyDown)
    return () => {
      document.body.style.overflow = previousOverflow
      window.removeEventListener('keydown', onKeyDown)
    }
  }, [pseudoFullscreen])
  const toggleFullscreen = () => {
    if (pseudoFullscreen) { setPseudoFullscreen(false); showControls(); return }
    if (document.fullscreenElement) { void document.exitFullscreen().catch(() => undefined); return }
    const player = playerRef.current
    if (!player) return
    // iOS and some standalone PWAs do not support the Fullscreen API on
    // arbitrary elements (or reject the request). Fall back to a CSS
    // viewport-filling mode so the button always works.
    const enterPseudoFullscreen = () => {
      setFullscreen(false)
      setPseudoFullscreen(true)
      showControls()
    }
    if (document.fullscreenEnabled === false || typeof player.requestFullscreen !== 'function') {
      enterPseudoFullscreen()
      return
    }
    try {
      const result = player.requestFullscreen() as Promise<void> | undefined
      if (result && typeof result.then === 'function') {
        result.then(
          () => {
            if (document.fullscreenElement) { setFullscreen(true); showControls() }
            else enterPseudoFullscreen()
          },
          () => enterPseudoFullscreen(),
        )
      } else {
        window.setTimeout(() => { if (!document.fullscreenElement) enterPseudoFullscreen() }, 250)
      }
    } catch {
      enterPseudoFullscreen()
    }
  }
  const togglePlay = () => {
    const video = videoRef.current
    if (!video) return
    if (video.paused) void video.play().catch(() => undefined)
    else video.pause()
    showControls()
  }
  const applyVolume = (next: number) => {
    const video = videoRef.current
    if (!video) return
    const level = Math.min(1, Math.max(0, next))
    video.volume = Math.pow(level, 3)
    video.muted = level === 0
    setVolume(level)
    setMuted(level === 0)
    showControls()
    // Save preference when user makes a deliberate change (not on slider drag)
    setVolumePreference(level)
  }
  const toggleMute = () => {
    const video = videoRef.current
    if (!video) return
    if (video.muted) {
      const level = volume === 0 ? 1 : volume
      video.volume = Math.pow(level, 3)
      video.muted = false
      setVolume(level)
    } else {
      video.muted = true
    }
    showControls()
  }
  // Scrolling over the volume bar raises or lowers the volume instead of
  // scrolling the page, matching the behaviour of most TV-style players.
  useEffect(() => {
    const element = volumeRef.current
    if (!element) return
    const onWheel = (event: WheelEvent) => {
      event.preventDefault()
      applyVolume((muted ? 0 : volume) + (event.deltaY < 0 ? 0.05 : -0.05))
    }
    element.addEventListener('wheel', onWheel, { passive: false })
    return () => element.removeEventListener('wheel', onWheel)
  }, [muted, volume])
  const jumpToLiveEdge = () => {
    const video = videoRef.current
    const edge = liveEdgeRef.current?.() ?? null
    if (!video || edge === null) return
    video.currentTime = edge
    setLiveBehind(0)
    showControls()
  }
  const isLive = !Number.isFinite(duration)
  const compatActive = compat !== null && compat.phase !== 'failed'
  const showBuffering = loading || buffering || compat?.phase === 'preparing' || compat?.phase === 'buffering'

  useEffect(() => {
    const controller = new AbortController()
    const videoElement = videoRef.current
    let active = true
    let hls: import('hls.js').default | undefined
    let transportStream: ReturnType<typeof import('mpegts.js').default.createPlayer> | undefined
    let compatSession: AudioCompatSession | undefined
    // A toggle restarts this effect, so clear any previous conversion state.
    setCompat(null)
    setCompatOffered(false)
    setLiveBehind(0)
    const bufferedEnd = () => {
      const buffered = videoElement?.buffered
      if (!videoElement || !buffered || buffered.length === 0) return null
      return buffered.end(buffered.length - 1)
    }
    liveEdgeRef.current = bufferedEnd
    // Only ever try the compatibility layer once per channel load. A failed
    // conversion falls back to native playback without offering the layer
    // again, so a persistent problem cannot cause a switch loop.
    let compatAttempted = false
    let switchingToCompat = false

    const stopNative = () => {
      hls?.destroy()
      hls = undefined
      transportStream?.destroy()
      transportStream = undefined
    }

    const requestPlayback = (playRequest: Promise<void> | void) => {
      void Promise.resolve(playRequest).catch(() => {
        // Browsers reject play() when autoplay is blocked and sometimes while
        // the media source is still attaching. The player keeps its own
        // controls, and the video element's error event reports real failures,
        // so do not surface a misleading "press play" error here.
        if (!active) return
        setLoading(false)
        setBuffering(false)
      })
    }

    const resetVideo = (video: HTMLVideoElement) => {
      try { video.pause() } catch { /* ignore */ }
      video.removeAttribute('src')
      video.load()
    }

    async function switchToCompat(source: ResolvedStream, sourceCodec: string | null) {
      if (!active || compatAttempted || switchingToCompat) return
      const video = videoElement
      if (!video) return
      if (!audioCompatEnabled() || !canUseAudioCompat()) return
      compatAttempted = true
      switchingToCompat = true
      stopNative()
      resetVideo(video)
      setWarning('')
      setCompat({
        phase: 'preparing',
        message: formatCompatMessage({ phase: 'preparing', sourceCodec, targetCodec: '', bufferedAhead: 0 }),
      })
      try {
        // Give the provider a moment to release the connection the native
        // player used; many IPTV accounts allow only one active session.
        await new Promise(resolve => window.setTimeout(resolve, 350))
        if (!active) return
        const { startAudioCompat } = await import('./audioCompat')
        let playbackStarted = false
        let fallingBack = false
        const session = await startAudioCompat({
          video,
          url: source.url,
          hls: source.isHls,
          sourceCodec,
          signal: controller.signal,
          onStatus: status => {
            if (!active) return
            if (status.phase === 'playing') playbackStarted = true
            setCompat({ phase: status.phase, message: formatCompatMessage(status) })
            if (status.phase !== 'failed' || !playbackStarted || fallingBack) return
            // The conversion failed after playback had started. Restore native
            // playback without offering the compatibility layer again.
            fallingBack = true
            compatSession = undefined
            setCompat(null)
            setWarning(`Compatibility audio failed: ${status.detail ?? 'unknown error'} Falling back to the browser's own player.`)
            window.setTimeout(() => {
              if (!active) return
              void startNative(source, false).catch(fallbackError => {
                if (active) {
                  setLoading(false)
                  setBuffering(false)
                  setError(fallbackError instanceof Error ? fallbackError.message : 'Could not restart native playback.')
                }
              })
            }, 200)
          },
        })
        if (!active) {
          session.stop()
          return
        }
        compatSession = session
      } catch (compatError) {
        if (!active) return
        const message = compatError instanceof Error ? compatError.message : String(compatError)
        setCompat(null)
        setWarning(`Compatibility audio failed: ${message} Falling back to the browser's own player.`)
        // Restore native playback without offering the compatibility layer a
        // second time.
        try {
          await startNative(source, false)
        } catch (fallbackError) {
          if (active) {
            setLoading(false)
            setBuffering(false)
            setError(fallbackError instanceof Error ? fallbackError.message : 'Could not restart native playback.')
          }
        }
      } finally {
        switchingToCompat = false
      }
    }

    async function startNative(source: ResolvedStream, allowCompat: boolean) {
      const video = videoElement
      if (!active || !video) return
      const compatPossible = allowCompat && transcodeEnabled && audioCompatEnabled() && canUseAudioCompat()

      if (source.isHls) {
        const { default: Hls } = await import('hls.js')
        if (!active) return
        if (Hls.isSupported()) {
          const player = new Hls(HLS_PLAYER_CONFIG)
          hls = player
          // hls.js knows the true live edge; prefer it over the buffered end.
          liveEdgeRef.current = () => player.liveSyncPosition ?? bufferedEnd()
          player.on(Hls.Events.ERROR, (_event, data) => {
            if (data.fatal && active && !switchingToCompat) {
              const message = data.type === Hls.ErrorTypes.NETWORK_ERROR
                ? 'The browser could not load the provider playlist or segments. The provider may block browser CORS requests.'
                : data.type === Hls.ErrorTypes.MEDIA_ERROR
                  ? 'The browser received the stream but could not decode its media format.'
                  : 'The provider could not play this stream in the browser.'
              setLoading(false)
              setBuffering(false)
              setError(current => current || message)
            }
          })
          player.on(Hls.Events.MANIFEST_PARSED, () => {
            if (!active) return
            const audioCodecs = [
              ...player.levels.map(level => level.audioCodec),
              ...player.audioTracks.map(track => track.audioCodec),
            ]
            const needsCompat = audioCodecs.some(codec => isCompatAudioCodec(codec) && Boolean(unsupportedAudioMessage(codec)))
            if (needsCompat) setCompatOffered(true)
            if (compatPossible && needsCompat) {
              const sourceCodec = audioCodecs.find(codec => isCompatAudioCodec(codec)) ?? null
              window.setTimeout(() => { void switchToCompat(source, sourceCodec) }, 0)
              return
            }
            if (!compatAttempted) {
              const audioWarning = audioCodecs.map(codec => unsupportedAudioMessage(codec)).find(Boolean)
              if (audioWarning) setWarning(audioWarning)
            }
            requestPlayback(video.play())
          })
          player.loadSource(source.url)
          player.attachMedia(video)
        } else if (video.canPlayType('application/vnd.apple.mpegurl')) {
          video.src = source.url
          requestPlayback(video.play())
        } else {
          throw new Error('This browser cannot play HLS streams.')
        }
      } else if (source.isTransportStream) {
        const { default: mpegts } = await import('mpegts.js')
        if (!active) return
        if (!mpegts.isSupported()) {
          if (compatPossible) {
            await switchToCompat(source, null)
            return
          }
          throw new Error('This browser cannot play MPEG-TS streams.')
        }
        const player = mpegts.createPlayer({ type: 'mpegts', isLive: true, url: source.url }, MPEGTS_PLAYER_CONFIG)
        transportStream = player
        player.on(mpegts.Events.MEDIA_INFO, (info: { audioCodec?: string }) => {
          if (!active) return
          const needsCompat = isCompatAudioCodec(info.audioCodec) && Boolean(unsupportedAudioMessage(info.audioCodec))
          if (needsCompat) setCompatOffered(true)
          if (compatPossible && needsCompat) {
            window.setTimeout(() => { void switchToCompat(source, info.audioCodec ?? null) }, 0)
            return
          }
          if (!compatAttempted) {
            const audioWarning = unsupportedAudioMessage(info.audioCodec)
            if (audioWarning) setWarning(audioWarning)
          }
        })
        player.on(mpegts.Events.ERROR, (type: string, details: string, info?: { msg?: string }) => {
          if (!active || switchingToCompat) return
          if (type === mpegts.ErrorTypes.MEDIA_ERROR && details === mpegts.ErrorDetails.MEDIA_MSE_ERROR &&
            /addSourceBuffer|can'?t play type|not supported/i.test(info?.msg ?? '')) {
            setWarning(current => current || 'Video is playing without sound because this browser cannot decode the channel\'s audio track. Try another quality of this channel or a device that supports its audio format.')
            return
          }
          setLoading(false)
          setBuffering(false)
          setError(current => current || (type === mpegts.ErrorTypes.NETWORK_ERROR
            ? 'The provider rejected the stream or blocked browser access.'
            : 'The browser could not decode this provider stream.'))
        })
        player.attachMediaElement(video)
        player.load()
        requestPlayback(player.play())
      } else {
        video.src = source.url
        requestPlayback(video.play())
      }
    }

    const play = async () => {
      try {
        const response = await authFetch(`/api/v1/channels/${channel.id}/play`, { signal: controller.signal, cache: 'no-store' })
        if (!response.ok) throw new Error(await getErrorMessage(response, 'Could not resolve this stream.'))
        const source = await response.json() as ResolvedStream
        if (!active) return
        await startNative(source, true)
      } catch (playError) {
        if (active && !controller.signal.aborted) {
          setLoading(false)
          setBuffering(false)
          setError(playError instanceof Error ? playError.message : 'Could not start this stream.')
        }
      }
    }
    void play()
    return () => {
      active = false
      controller.abort()
      liveEdgeRef.current = null
      stopNative()
      compatSession?.stop()
      if (videoElement) {
        try { videoElement.pause() } catch { /* ignore */ }
        videoElement.removeAttribute('src')
        videoElement.load()
      }
    }
    // Toggling the conversion restarts playback so the new setting applies
    // without reloading the page.
  }, [channel.id, transcodeEnabled])

  const fullscreenActive = fullscreen || pseudoFullscreen
  return <section ref={playerRef} className={`player-inline ${theatre ? 'theatre-mode' : ''} ${pseudoFullscreen ? 'pseudo-fullscreen' : ''}`} aria-labelledby="player-title">
      <div
        className="player-screen"
        onPointerMove={event => { if (event.pointerType === 'mouse') showControls() }}
        onPointerLeave={event => { if (event.pointerType === 'mouse' && playing) setControlsVisible(false) }}
      >
        <video
          ref={videoRef}
          autoPlay
          playsInline
          aria-label={channel.name}
          onPointerUp={event => {
            if (event.pointerType === 'mouse') togglePlay()
            else toggleControls()
          }}
          onPlay={() => setPlaying(true)}
          onPlaying={() => { setLoading(false); setBuffering(false); setError('') }}
          onPause={() => { setPlaying(false); setBuffering(false) }}
          onWaiting={() => setBuffering(true)}
          onTimeUpdate={event => {
            const video = event.currentTarget
            setCurrentTime(video.currentTime)
            const edge = liveEdgeRef.current?.() ?? null
            setLiveBehind(edge !== null ? Math.max(0, edge - video.currentTime) : 0)
          }}
          onDurationChange={event => setDuration(event.currentTarget.duration)}
          onVolumeChange={event => setMuted(event.currentTarget.muted)}
          onError={() => { setLoading(false); setBuffering(false); setError(current => current || 'The provider stream could not be played in this browser.') }}
        />
        {showBuffering && <div className={`player-loading${compatActive ? ' compat' : ''}`} role="status">
          <span className="player-loading-spinner" aria-hidden="true" />
          <span>{compat && compat.phase !== 'failed'
            ? compat.phase === 'preparing' ? 'Preparing audio compatibility…' : 'Buffering converted audio…'
            : loading ? 'Connecting to provider…' : 'Buffering video…'}</span>
          {compat && compat.phase !== 'failed' && <small className="player-loading-detail">{compat.phase === 'preparing'
            ? 'Transcoding the Dolby audio track in your browser; video is untouched.'
            : 'Building a short buffer of converted audio. This usually takes a few seconds.'}</small>}
        </div>}
        <div className={`player-controls ${controlsVisible ? '' : 'hidden'}`}>
          <button type="button" className="player-control-button" onClick={togglePlay} aria-label={playing ? 'Pause' : 'Play'} title={playing ? 'Pause' : 'Play'}>{playing ? <PauseIcon /> : <PlayIcon />}</button>
          <button type="button" className="player-control-button" onClick={toggleMute} aria-label={muted ? 'Unmute' : 'Mute'} title={muted ? 'Unmute' : 'Mute'}>{muted || volume === 0 ? <VolumeMutedIcon /> : <VolumeIcon />}</button>
          <span className="player-volume-wrap" ref={volumeRef}>
            <input className="player-volume" type="range" min="0" max="1" step="0.01" value={muted ? 0 : volume} aria-label="Volume" aria-valuetext={`${Math.round((muted ? 0 : volume) * 100)}%`} onChange={event => applyVolume(Number(event.target.value))} />
          </span>
          <span className="player-time">{formatPlayerTime(currentTime)}</span>
          {isLive
            ? liveBehind >= 5
              ? <button type="button" className="player-live-behind" onClick={jumpToLiveEdge} title={`${formatPlayerTime(liveBehind)} behind the live edge — click to catch up`}>LIVE · {formatPlayerTime(liveBehind)} behind</button>
              : <span className="player-live">LIVE</span>
            : <input className="player-seek" type="range" min="0" max={duration} step="0.5" value={Math.min(currentTime, duration)} aria-label="Seek" onChange={event => { const video = videoRef.current; if (video) video.currentTime = Number(event.target.value) }} />}
          <button type="button" className={`player-control-button ${theatre ? 'active' : ''}`} aria-pressed={theatre} aria-label="Theatre mode" title="Theatre mode" onClick={() => setTheatre(value => !value)}><TheatreIcon /></button>
          {compatOffered && <button type="button" className={`player-control-button ${transcodeEnabled ? 'active' : ''}`} aria-pressed={transcodeEnabled} aria-label={transcodeEnabled ? 'Turn off audio conversion' : 'Turn on audio conversion'} title={transcodeEnabled ? 'Audio conversion on — click to play without converting' : 'Audio conversion off — click to convert the audio in your browser'} onClick={() => setTranscodeEnabled(value => !value)}><TranscodeIcon /></button>}
          <button type="button" className="player-control-button" aria-label={fullscreenActive ? 'Exit fullscreen' : 'Fullscreen'} title={fullscreenActive ? 'Exit fullscreen' : 'Fullscreen'} onClick={toggleFullscreen}>{fullscreenActive ? <ExitFullscreenIcon /> : <FullscreenIcon />}</button>
        </div>
      </div>
      <header className="player-header"><div><p className="eyebrow">NOW PLAYING · {channel.providerName}</p><h2 id="player-title">{channel.name}</h2></div><div className="player-actions"><button type="button" className="player-close" onClick={onClose} aria-label="Close player">×</button></div></header>
      {error && <p className="player-error" role="alert">{error}</p>}
      {warning && <p className="player-warning" role="status">{warning}</p>}
      {compat && <p className={`player-compat ${compat.phase === 'failed' ? 'failed' : ''}`} role="status">{compat.message}</p>}
      <ProgrammeList channel={channel} />
    </section>
}

function PlayIcon() {
  return <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 5v14l11-7z" fill="currentColor" /></svg>
}

function ListIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true"><path d="M9 6h11M9 12h11M9 18h11" /><path d="M4 6h.01M4 12h.01M4 18h.01" strokeWidth="2.6" /></svg>
}

function GuideIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true"><rect x="3" y="5" width="18" height="14" rx="2" /><path d="M3 9h18M9 9v10" /></svg>
}

function PauseIcon() {
  return <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M7 5h4v14H7zM13 5h4v14h-4z" fill="currentColor" /></svg>
}

function VolumeIcon() {
  return <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9v6h4l5 4V5L8 9H4z" fill="currentColor" /><path d="M16.5 8.5a5 5 0 0 1 0 7" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" /></svg>
}

function VolumeMutedIcon() {
  return <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9v6h4l5 4V5L8 9H4z" fill="currentColor" /><path d="M17 9l5 6M22 9l-5 6" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" /></svg>
}

function TheatreIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true"><rect x="3" y="5" width="18" height="14" rx="2" /><path d="M8 5v14M16 5v14" /></svg>
}

function TranscodeIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M4 8h13M14 5l3 3-3 3M20 16H7M10 13l-3 3 3 3" /></svg>
}

function FullscreenIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true"><path d="M4 9V5h4M20 9V5h-4M4 15v4h4M20 15v4h-4" /></svg>
}

function ExitFullscreenIcon() {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true"><path d="M9 4v5H4M15 4v5h5M9 20v-5H4M15 20v-5h5" /></svg>
}

function formatPlayerTime(seconds: number) {
  if (!Number.isFinite(seconds) || seconds < 0) return '0:00'
  const total = Math.floor(seconds)
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const remainder = total % 60
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, '0')}:${String(remainder).padStart(2, '0')}` : `${minutes}:${String(remainder).padStart(2, '0')}`
}

type EpgProgram = { channelId: string; title: string; description: string | null; startUtc: string; stopUtc: string; isNow: boolean }

function ProgrammeList({ channel, onClose }: { channel: LiveChannel; onClose?: () => void }) {
  const [programs, setPrograms] = useState<EpgProgram[]>([])
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(true)
  const [expanded, setExpanded] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    authFetch(`/api/v1/channels/${channel.id}/epg`, { signal: controller.signal, cache: 'no-store' })
      .then(async response => { if (!response.ok) throw new Error(await getErrorMessage(response, 'Guide unavailable')); return response.json() as Promise<EpgProgram[]> })
      .then(data => { setPrograms(data); setLoading(false) })
      .catch(cause => { if (!controller.signal.aborted) { setError(cause instanceof Error ? cause.message : 'Guide unavailable'); setLoading(false) } })
    return () => controller.abort()
  }, [channel.id])
  // Keep the list compact so the channel picker below stays reachable: show
  // the current programme plus what follows it until the user asks for more.
  const nowIndex = programs.findIndex(program => program.isNow)
  const collapsedLimit = nowIndex === -1 ? 2 : nowIndex + 2
  const visiblePrograms = expanded ? programs : programs.slice(0, Math.max(2, collapsedLimit))
  return <section className="programme-list" aria-label={`Programmes for ${channel.name}`}>
    <header className="programme-list-heading">
      <h2>Now &amp; Next</h2>
      <div className="programme-list-actions">
        <EventBell type="EpgEventStart" entityId={channel.id} label={`a new programme on ${channel.name}`} />
        {onClose && <button type="button" className="programme-list-close" onClick={onClose} aria-label="Close guide">×</button>}
      </div>
    </header>
    {loading && <p className="programme-list-status" role="status">Loading guide…</p>}
    {!loading && error && <p className="programme-list-status">{error}</p>}
    {!loading && !error && programs.length === 0 && <p className="programme-list-status">No guide data from provider.</p>}
    {!loading && !error && visiblePrograms.length > 0 && <ol className="programme-list-items">
      {visiblePrograms.map(program => <li key={`${program.startUtc}-${program.title}`} className={program.isNow ? 'current' : ''}>
        <time dateTime={program.startUtc}>{new Date(program.startUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })} – {new Date(program.stopUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</time>
        <div><strong>{program.title}</strong>{program.description && <p title={program.description}>{program.description}</p>}</div>
        {program.isNow && <span>ON NOW</span>}
      </li>)}
    </ol>}
    {!loading && !error && programs.length > 2 && <button type="button" className="programme-list-toggle" aria-expanded={expanded} onClick={() => setExpanded(value => !value)}>{expanded ? 'Show fewer' : `Show all ${programs.length} programmes`}</button>}
  </section>
}

const EPG_CHANNEL_WIDTH = 288
const EPG_ROW_HEIGHT = 92
const EPG_RULER_HEIGHT = 50
const EPG_TICK_MINUTES = 30
const EPG_TICK_WIDTH = 88
const EPG_TICK_COUNT = 48
const EPG_TIMELINE_WIDTH = EPG_TICK_COUNT * EPG_TICK_WIDTH

function ProgrammeGuideGrid({ channels, resetKey, hasMore, loadingMore, onLoadMore, onPlay }: {
  channels: LiveChannel[]; resetKey: string; hasMore: boolean; loadingMore: boolean; onLoadMore: () => void; onPlay: (channel: LiveChannel) => void
}) {
  const scrollRef = useRef<HTMLDivElement>(null)
  const cacheRef = useRef(new Map<number, EpgProgram[]>())
  const centeredRef = useRef(false)
  const [scrollTop, setScrollTop] = useState(0)
  const [scrollLeft, setScrollLeft] = useState(0)
  const [viewportHeight, setViewportHeight] = useState(560)
  const [clockMs, setClockMs] = useState(() => Date.now())
  useEffect(() => {
    const timer = window.setInterval(() => setClockMs(Date.now()), 60_000)
    return () => window.clearInterval(timer)
  }, [])
  useEffect(() => {
    const element = scrollRef.current
    if (!element) return
    const resize = () => setViewportHeight(element.clientHeight)
    resize()
    const observer = new ResizeObserver(resize)
    observer.observe(element)
    return () => observer.disconnect()
  }, [])
  useEffect(() => {
    setScrollTop(0)
    if (scrollRef.current) scrollRef.current.scrollTop = 0
  }, [resetKey])
  const now = new Date(clockMs)
  const start = new Date(now)
  start.setMinutes(now.getMinutes() < 30 ? 0 : 30, 0, 0)
  const timelineStartMs = start.getTime() - 60 * 60 * 1000
  const timelineEndMs = timelineStartMs + EPG_TICK_COUNT * EPG_TICK_MINUTES * 60 * 1000
  const ticks = Array.from({ length: EPG_TICK_COUNT }, (_, index) => new Date(timelineStartMs + index * EPG_TICK_MINUTES * 60 * 1000))
  const nowOffset = (now.getTime() - timelineStartMs) / (EPG_TICK_MINUTES * 60 * 1000) * EPG_TICK_WIDTH
  useEffect(() => {
    const element = scrollRef.current
    if (centeredRef.current || !element) return
    centeredRef.current = true
    element.scrollLeft = Math.max(0, EPG_CHANNEL_WIDTH + nowOffset - element.clientWidth * 0.3)
  }, [nowOffset])
  const rowsScrollTop = Math.max(0, scrollTop - EPG_RULER_HEIGHT)
  const firstRow = Math.max(0, Math.floor(rowsScrollTop / EPG_ROW_HEIGHT) - 2)
  const lastRow = Math.min(channels.length, Math.ceil((rowsScrollTop + viewportHeight) / EPG_ROW_HEIGHT) + 2)
  const visibleRows = Array.from({ length: Math.max(0, lastRow - firstRow) }, (_, index) => firstRow + index)
  useEffect(() => {
    if (!hasMore || channels.length === 0) return
    if (scrollTop + viewportHeight >= channels.length * EPG_ROW_HEIGHT - 900) onLoadMore()
  }, [scrollTop, viewportHeight, channels.length, hasMore, onLoadMore])
  return <section className="epg-guide" aria-label="Programme guide">
    <div className="epg-scroll" ref={scrollRef} onScroll={event => { setScrollTop(event.currentTarget.scrollTop); setScrollLeft(event.currentTarget.scrollLeft) }}>
      <div className="epg-board" style={{ width: EPG_CHANNEL_WIDTH + EPG_TIMELINE_WIDTH }}>
        <div className="epg-ruler" style={{ height: EPG_RULER_HEIGHT }}>
          <div className="epg-channel-heading" style={{ width: EPG_CHANNEL_WIDTH }}><span>CHANNEL</span></div>
          <div className="epg-times" style={{ width: EPG_TIMELINE_WIDTH }}>
            {ticks.map((time, index) => <time key={time.toISOString()} style={{ left: index * EPG_TICK_WIDTH }}>{time.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</time>)}
          </div>
        </div>
        <div className="epg-rows" style={{ height: channels.length * EPG_ROW_HEIGHT }}>
          {visibleRows.map(index => {
            const channel = channels[index]
            return <EpgScheduleRow key={channel.id} channel={channel} cache={cacheRef.current} timelineStartMs={timelineStartMs} timelineEndMs={timelineEndMs} now={now} top={index * EPG_ROW_HEIGHT} scrollLeft={scrollLeft} onPlay={() => onPlay(channel)} />
          })}
        </div>
        {loadingMore && <div className="epg-more" style={{ left: EPG_CHANNEL_WIDTH }}>Loading more channels…</div>}
        <span className="epg-now-marker" style={{ left: EPG_CHANNEL_WIDTH + nowOffset, top: EPG_RULER_HEIGHT, height: channels.length * EPG_ROW_HEIGHT }} />
      </div>
    </div>
  </section>
}

function EpgScheduleRow({ channel, cache, timelineStartMs, timelineEndMs, now, top, scrollLeft, onPlay }: {
  channel: LiveChannel; cache: Map<number, EpgProgram[]>; timelineStartMs: number; timelineEndMs: number; now: Date; top: number; scrollLeft: number; onPlay: () => void
}) {
  const [programs, setPrograms] = useState<EpgProgram[]>(() => cache.get(channel.id) ?? [])
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(() => !cache.has(channel.id))
  useEffect(() => {
    const cached = cache.get(channel.id)
    if (cached) {
      setPrograms(cached)
      setLoading(false)
      return
    }
    const controller = new AbortController()
    authFetch(`/api/v1/channels/${channel.id}/epg`, { signal: controller.signal, cache: 'no-store' })
      .then(async response => { if (!response.ok) throw new Error(await getErrorMessage(response, 'Guide unavailable')); return response.json() as Promise<EpgProgram[]> })
      .then(data => { cache.set(channel.id, data); setPrograms(data); setLoading(false) })
      .catch(cause => { if (!controller.signal.aborted) { setError(cause instanceof Error ? cause.message : 'Guide unavailable'); setLoading(false) } })
    return () => controller.abort()
  }, [channel.id, cache])
  const visiblePrograms = programs.filter(program => new Date(program.stopUtc).getTime() > timelineStartMs && new Date(program.startUtc).getTime() < timelineEndMs)
  const statusLeft = Math.max(12, scrollLeft - EPG_CHANNEL_WIDTH + 12)
  return <div className="epg-lane" style={{ top, width: EPG_CHANNEL_WIDTH + EPG_TIMELINE_WIDTH, height: EPG_ROW_HEIGHT }}>
    <button type="button" className="epg-channel-heading" style={{ width: EPG_CHANNEL_WIDTH }} onClick={onPlay} aria-label={`Play ${channel.name}`}>
      <div className="epg-channel-logo">{channel.logoUrl ? <img src={channel.logoUrl} alt="" loading="lazy" /> : channel.name.trim().charAt(0).toUpperCase()}</div>
      <div><small>{channel.channelNumber || channel.category || 'LIVE CHANNEL'}</small><strong>{channel.name}</strong><span>{channel.providerName}</span></div>
      <span className="epg-channel-play" aria-hidden="true">▶</span>
    </button>
    <div className="epg-program-track" style={{ width: EPG_TIMELINE_WIDTH }}>
      {loading ? <span className="epg-row-status" style={{ left: statusLeft }}>Loading…</span> : error ? <span className="epg-row-status" style={{ left: statusLeft }}>{error}</span> : visiblePrograms.map(program => {
        const programStart = new Date(program.startUtc).getTime()
        const programStop = new Date(program.stopUtc).getTime()
        const isNow = programStart <= now.getTime() && programStop > now.getTime()
        const left = Math.max(0, (programStart - timelineStartMs) / (EPG_TICK_MINUTES * 60 * 1000) * EPG_TICK_WIDTH)
        const right = Math.min(EPG_TIMELINE_WIDTH, (programStop - timelineStartMs) / (EPG_TICK_MINUTES * 60 * 1000) * EPG_TICK_WIDTH)
        return <button type="button" key={`${program.startUtc}-${program.title}`} className={`epg-program ${isNow ? 'current' : ''}`} style={{ left, width: Math.max(44, right - left - 3) }} onClick={onPlay} title={`${program.title} · ${new Date(program.startUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`}>
          <strong>{program.title}</strong>
          <small>{new Date(program.startUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })} – {new Date(program.stopUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</small>
          {isNow && <span>ON NOW</span>}
        </button>
      })}
      {!loading && !error && visiblePrograms.length === 0 && <span className="epg-row-status" style={{ left: statusLeft }}>No guide data from provider</span>}
    </div>
  </div>
}

export default App
