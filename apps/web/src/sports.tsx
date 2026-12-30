import { useEffect, useMemo, useRef, useState } from 'react'
import { authFetch } from './auth'
import { EventBell } from './notifications'
import { readScopedString, readScopedStrings, writeScopedJson, writeScopedString } from './userStorage'
import './sports.css'

export type TeamSummary = {
  id: number
  name: string
  shortName: string | null
  logoUrl: string | null
  country: string | null
}

export type SportsBroadcast = {
  id: number
  channelId: number
  providerId: number
  providerName: string
  channelName: string
  logoUrl: string | null
  category: string | null
  language: string | null
  quality: string | null
  programmeTitle: string | null
  startUtc: string
  endUtc: string
  matchConfidence: number
  isProvisional: boolean
  isFavorite: boolean
}

export type FixtureSession = {
  label: string
  startUtc: string
  endUtc: string | null
}

type FixtureSummary = {
  id: number
  competitionId: number
  competitionName: string
  homeTeam: TeamSummary | null
  awayTeam: TeamSummary | null
  scheduledAtUtc: string
  status: string
  homeScore: number | null
  awayScore: number | null
  broadcasts: SportsBroadcast[]
  sport: string
  name: string | null
  venue: string | null
  hasExactStartTime: boolean
  sessions: FixtureSession[] | null
}

type CompetitionSummary = {
  id: number
  name: string
  code: string | null
  logoUrl: string | null
  region: string | null
  country: string | null
  sport: string
}

type FixturePage = {
  items: FixtureSummary[]
  totalCount: number
  page: number
  pageSize: number
  competitions: CompetitionSummary[]
  languages: string[]
  qualities: string[]
  sports: string[]
}

type SyncResult = {
  providerConfigured: boolean
  competitionCount: number
  teamCount: number
  fixtureCount: number
  broadcastCount: number
  syncedAtUtc: string
}

const emptyPage: FixturePage = { items: [], totalCount: 0, page: 1, pageSize: 100, competitions: [], languages: [], qualities: [], sports: [] }
const SOON_WINDOW_MS = 15 * 60 * 1000
const SOCCER_MATCH_DURATION_MS = 150 * 60 * 1000

function utcDateKey(date = new Date()) {
  return date.toISOString().slice(0, 10)
}

function addDays(key: string, days: number) {
  const date = new Date(`${key}T00:00:00Z`)
  date.setUTCDate(date.getUTCDate() + days)
  return date.toISOString().slice(0, 10)
}

function dayLabel(key: string) {
  const today = utcDateKey()
  if (key === today) return 'Today'
  if (key === addDays(today, 1)) return 'Tomorrow'
  if (key === addDays(today, -1)) return 'Yesterday'
  const date = new Date(`${key}T12:00:00Z`)
  return Number.isNaN(date.getTime())
    ? key
    : date.toLocaleDateString([], { weekday: 'long', day: 'numeric', month: 'long' })
}

function daySubLabel(key: string) {
  const date = new Date(`${key}T12:00:00Z`)
  return Number.isNaN(date.getTime())
    ? ''
    : date.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' })
}

function formatTime(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? '--:--' : date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
}

function statusClass(status: string) {
  const value = status.toLocaleLowerCase()
  if (value === 'live') return 'live'
  if (value === 'half-time') return 'half-time'
  if (value === 'finished') return 'finished'
  if (value === 'postponed' || value === 'cancelled' || value === 'suspended') return 'inactive'
  return 'scheduled'
}

function statusLabel(status: string) {
  const value = status.toLocaleLowerCase()
  if (value === 'half-time') return 'HT'
  if (value === 'finished') return 'FT'
  if (value === 'live') return 'Live'
  if (value === 'postponed') return 'Postponed'
  if (value === 'cancelled') return 'Cancelled'
  if (value === 'suspended') return 'Suspended'
  return ''
}

// Competitions are grouped in the order fans usually look for them:
// Premier League, internationals, Champions League, other cups, Championship,
// La Liga, then everything else alphabetically.
function competitionRank(name: string) {
  const value = name.toLocaleLowerCase()
  if (value.includes('premier league')) return 0
  if (value.includes('champions league')) return 2
  if (value.includes('europa') || value.includes('conference league') || value.includes('fa cup') ||
      value.includes('league cup') || value.includes('carabao') || value.includes('community shield') ||
      value.includes('copa del rey') || value.includes('coupe de france') || value.includes('dfb-pokal')) return 3
  if (value.includes('world cup') || value.includes('international') || value.includes('european championship') ||
      value.includes('nations league') || value.includes('copa america') || value.includes('copa américa') ||
      value.includes('africa cup') || value.includes('friendlies') || /(^|\s)euro(\s|$)/.test(value)) return 1
  if (value.includes('championship')) return 4
  if (value.includes('la liga') || value.includes('laliga') || value.includes('primera division') || value.includes('primera división')) return 5
  return 6
}

function compareCompetitions(a: string, b: string) {
  return competitionRank(a) - competitionRank(b) || a.localeCompare(b)
}

function effectiveFixtureStatus(fixture: FixtureSummary, now: number) {
  const status = fixture.status.toLocaleLowerCase()
  if (fixture.sport.toLocaleLowerCase() !== 'soccer' ||
      !['scheduled', 'live', 'half-time'].includes(status)) return status

  const elapsed = now - new Date(fixture.scheduledAtUtc).getTime()
  if (elapsed < 0) return status
  if (elapsed >= SOCCER_MATCH_DURATION_MS) return 'finished'
  return status === 'scheduled' ? 'live' : status
}

function kickoffState(fixture: FixtureSummary, status: string, now: number) {
  const live = status === 'live' || status === 'half-time'
  const inactive = status === 'finished' || status === 'postponed' || status === 'cancelled' || status === 'suspended'
  const diff = new Date(fixture.scheduledAtUtc).getTime() - now
  const soon = !live && !inactive && status === 'scheduled' && diff > 0 && diff <= SOON_WINDOW_MS
  return { live, soon, diff }
}

function soonLabel(diff: number) {
  const minutes = Math.ceil(diff / 60000)
  return minutes <= 1 ? 'Starting soon' : `In ${minutes}m`
}

function matchesSport(text: string, query: string) {
  const term = query.trim().toLocaleLowerCase()
  if (!term) return true
  return text.toLocaleLowerCase().includes(term)
}

function FollowButton({ team, following, onToggle }: { team: TeamSummary; following: boolean; onToggle: () => void }) {
  return <button
    type="button"
    className={`sport-follow ${following ? 'is-following' : ''}`}
    aria-pressed={following}
    aria-label={`${following ? 'Unfollow' : 'Follow'} ${team.name}`}
    title={`${following ? 'Unfollow' : 'Follow'} ${team.name}`}
    onClick={onToggle}
  >{following ? '★' : '☆'}</button>
}

function TeamBadge({ team }: { team: TeamSummary }) {
  return <span className="sport-team-badge" title={team.name}>
    {team.logoUrl
      ? <img src={team.logoUrl} alt="" loading="lazy" onError={event => { event.currentTarget.style.display = 'none' }} />
      : <span aria-hidden="true">{team.name.trim().charAt(0).toUpperCase() || '?'}</span>}
  </span>
}

function broadcastTitle(broadcast: SportsBroadcast) {
  const time = `${formatTime(broadcast.startUtc)}–${formatTime(broadcast.endUtc)}`
  const parts = [broadcast.channelName, broadcast.programmeTitle, time, broadcast.language, broadcast.quality]
    .filter((part): part is string => Boolean(part))
  const confidence = broadcast.isProvisional
    ? `Possible match (${broadcast.matchConfidence}%)`
    : `Confirmed match (${broadcast.matchConfidence}%)`
  return `${parts.join(' · ')} — ${confidence}`
}

// The final session of a darts day has no stated end time, so only its start
// is shown; earlier sessions end when the next session starts.
function sessionTimeLabel(session: FixtureSession) {
  const time = session.endUtc
    ? `${formatTime(session.startUtc)}–${formatTime(session.endUtc)}`
    : formatTime(session.startUtc)
  return `${session.label} ${time}`
}

const COLLAPSED_BROADCASTS = 3

function prioritizeBroadcasts(broadcasts: SportsBroadcast[], favoriteCategories: Set<string>) {
  return [...broadcasts].sort((a, b) => {
    const channel = Number(b.isFavorite) - Number(a.isFavorite)
    if (channel !== 0) return channel
    const aCategory = a.category !== null && favoriteCategories.has(a.category) ? 1 : 0
    const bCategory = b.category !== null && favoriteCategories.has(b.category) ? 1 : 0
    return bCategory - aCategory
  })
}

function distinctBroadcasts(broadcasts: SportsBroadcast[]) {
  const seen = new Set<string>()
  const distinct: SportsBroadcast[] = []
  for (const broadcast of broadcasts) {
    const key = broadcast.channelName
      .replace(/[\s\u00b2\u00b3\u00b9\u2070-\u209f\uFFFD]+$/gu, '')
      .trim()
      .toLocaleLowerCase()
    if (seen.has(key)) continue
    seen.add(key)
    distinct.push(broadcast)
    if (distinct.length === COLLAPSED_BROADCASTS) break
  }
  return distinct
}

function BroadcastList({ broadcasts, expanded, favoriteCategories, showTimes, onToggle, onPlay }: {
  broadcasts: SportsBroadcast[]
  expanded: boolean
  favoriteCategories: Set<string>
  showTimes?: boolean
  onToggle: () => void
  onPlay: (broadcast: SportsBroadcast) => void
}) {
  if (broadcasts.length === 0) return <p className="sport-row-nobroadcast">No channel matched</p>

  const ordered = prioritizeBroadcasts(broadcasts, favoriteCategories)
  const visible = expanded ? ordered : distinctBroadcasts(ordered)
  const hiddenCount = broadcasts.length - visible.length

  return <>
    <ul className={`sport-channels ${expanded ? 'is-expanded' : ''}`}>
      {visible.map(broadcast => <li key={broadcast.id}>
        <button
          type="button"
          className={`sport-channel ${broadcast.isProvisional ? 'is-provisional' : ''}`}
          title={broadcastTitle(broadcast)}
          onClick={() => onPlay(broadcast)}
        >
          <span className="sport-channel-play" aria-hidden="true">▶</span>
          {broadcast.isFavorite && <span className="sport-channel-star" title="Favourite channel" aria-hidden="true">★</span>}
          {showTimes && <span className="sport-channel-time">{formatTime(broadcast.startUtc)}</span>}
          <span className="sport-channel-name">{broadcast.channelName}</span>
          {broadcast.quality && <span className="sport-channel-tag">{broadcast.quality}</span>}
        </button>
      </li>)}
    </ul>
    {broadcasts.length > COLLAPSED_BROADCASTS && <button
      type="button"
      className="sport-channel-toggle"
      aria-expanded={expanded}
      onClick={onToggle}
    >
      {expanded ? 'Show fewer streams' : `Show all ${broadcasts.length} streams`}
      {!expanded && <span className="sport-channel-more">+{hiddenCount}</span>}
      <span className={`sport-channel-chevron ${expanded ? 'is-open' : ''}`} aria-hidden="true">⌄</span>
    </button>}
  </>
}

// Single-select dropdown that mirrors the Live TV "Category" control so the
// sports filters share the same styling and behaviour.
function SmartSelect({ label, value, placeholder, options, onChange }: {
  label: string
  value: string
  placeholder: string
  options: { value: string; label: string }[]
  onChange: (value: string) => void
}) {
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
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
  const visible = options.filter(option => matchesSport(option.label, query))
  return <div className="smart-dropdown" ref={rootRef}>
    <span className="smart-label">{label}</span>
    <button type="button" className="smart-trigger" aria-haspopup="listbox" aria-expanded={open} onClick={() => { setOpen(current => !current); setQuery('') }}>
      <span>{selected?.label ?? placeholder}</span><span className="smart-chevron" aria-hidden="true">⌄</span>
    </button>
    {open && <div className="smart-menu">
      <input autoFocus type="search" className="smart-search" aria-label={`Search ${label.toLowerCase()}`} placeholder={`Find ${label.toLowerCase()}…`} value={query} onChange={event => setQuery(event.target.value)} />
      <div className="smart-options" role="listbox" aria-label={label}>
        {visible.length > 0 ? visible.map(option => <button
          type="button"
          role="option"
          aria-selected={value === option.value}
          className="smart-option"
          key={option.value}
          onClick={() => { onChange(option.value); setOpen(false) }}
        >{option.label}</button>) : <p className="smart-no-options">No matching options</p>}
      </div>
    </div>}
  </div>
}

// Multiselect dropdown: same look as the Live TV "Category" control but every
// row carries a checkbox so several values can be filtered at once.
function SmartMultiSelect({ label, noun, selected, placeholder, options, onToggle, onClear }: {
  label: string
  noun: string
  selected: string[]
  placeholder: string
  options: { value: string; label: string }[]
  onToggle: (value: string) => void
  onClear: () => void
}) {
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const rootRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!open) return
    const close = (event: PointerEvent) => { if (!rootRef.current?.contains(event.target as Node)) setOpen(false) }
    const key = (event: KeyboardEvent) => { if (event.key === 'Escape') setOpen(false) }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    return () => { document.removeEventListener('pointerdown', close); document.removeEventListener('keydown', key) }
  }, [open])
  const visible = options.filter(option => matchesSport(option.label, query))
  const selectedLabels = selected
    .map(value => options.find(option => option.value === value)?.label)
    .filter((label): label is string => Boolean(label))
  const triggerLabel = selected.length === 0
    ? placeholder
    : selected.length === 1 ? selectedLabels[0] ?? placeholder : `${selected.length} ${noun}`
  return <div className="smart-dropdown" ref={rootRef}>
    <span className="smart-label">{label}</span>
    <button type="button" className="smart-trigger" aria-haspopup="listbox" aria-expanded={open} onClick={() => { setOpen(current => !current); setQuery('') }}>
      <span>{triggerLabel}</span><span className="smart-chevron" aria-hidden="true">⌄</span>
    </button>
    {open && <div className="smart-menu">
      <div className="smart-menu-head">
        <input autoFocus type="search" className="smart-search" aria-label={`Search ${label.toLowerCase()}`} placeholder={`Find ${label.toLowerCase()}…`} value={query} onChange={event => setQuery(event.target.value)} />
        <button
          type="button"
          className="sport-ms-clear"
          aria-label="Clear selection"
          title="Clear selection"
          onClick={onClear}
          disabled={selected.length === 0}
        >✕</button>
      </div>
      <div className="smart-options sport-ms-options" role="listbox" aria-label={label} aria-multiselectable="true">
        {visible.length > 0 ? visible.map(option => <label className="sport-ms-option" key={option.value}>
          <span>{option.label}</span>
          <input type="checkbox" checked={selected.includes(option.value)} onChange={() => onToggle(option.value)} />
        </label>) : <p className="smart-no-options">No matching {noun}</p>}
      </div>
    </div>}
  </div>
}

function SportPage({
  isAdmin, storageScope, favoriteCategories, onPlay, followedTeams, onToggleFollow, followedSports, onToggleSport,
  initialTeam = '', initialSport = ''
}: {
  isAdmin: boolean
  storageScope: string | null
  favoriteCategories: string[]
  onPlay: (broadcast: SportsBroadcast) => void
  followedTeams: TeamSummary[]
  onToggleFollow: (team: TeamSummary) => void
  followedSports: string[]
  onToggleSport: (sport: string) => void
  initialTeam?: string
  initialSport?: string
}) {
  const [page, setPage] = useState<FixturePage>(emptyPage)
  const [day, setDay] = useState(() => utcDateKey())
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [reloadVersion, setReloadVersion] = useState(0)

  const [selectedCompetitions, setSelectedCompetitions] = useState<string[]>(() => readScopedStrings('signal.sportsCompetitions', storageScope))
  const [team, setTeam] = useState(() => initialTeam || readScopedString('signal.sportsTeam', storageScope))
  const [selectedSports, setSelectedSports] = useState<string[]>(() => initialSport ? [initialSport] : readScopedStrings('signal.sportsSports', storageScope))
  const [language, setLanguage] = useState(() => readScopedString('signal.sportsLanguage', storageScope))
  const [quality, setQuality] = useState(() => readScopedString('signal.sportsQuality', storageScope))
  const [now, setNow] = useState(() => Date.now())

  const [syncing, setSyncing] = useState(false)
  const [syncMessage, setSyncMessage] = useState('')
  const [syncError, setSyncError] = useState('')
  const [expandedFixtures, setExpandedFixtures] = useState<Set<number>>(() => new Set())
  const favoriteCategorySet = useMemo(() => new Set(favoriteCategories), [favoriteCategories])

  const sportKey = selectedSports.join(',')
  const competitionKey = selectedCompetitions.join(',')

  // Keep the competition list in sync with the chosen sports so users only see
  // competitions that can actually match the current sport filter.
  const competitionOptions = useMemo(() => {
    const sports = new Set(selectedSports)
    return [...page.competitions]
      .filter(competition => sports.size === 0 || sports.has(competition.sport))
      .sort((a, b) => compareCompetitions(a.name, b.name))
      .map(competition => ({ value: String(competition.id), label: competition.name }))
  }, [page.competitions, selectedSports])

  useEffect(() => { writeScopedJson('signal.sportsCompetitions', storageScope, selectedCompetitions) }, [selectedCompetitions, storageScope])
  useEffect(() => { writeScopedJson('signal.sportsSports', storageScope, selectedSports) }, [selectedSports, storageScope])
  useEffect(() => { writeScopedString('signal.sportsTeam', storageScope, team) }, [team, storageScope])
  useEffect(() => { writeScopedString('signal.sportsLanguage', storageScope, language) }, [language, storageScope])
  useEffect(() => { writeScopedString('signal.sportsQuality', storageScope, quality) }, [quality, storageScope])

  // Drop remembered competitions that are no longer available for the chosen sports.
  useEffect(() => {
    if (page.competitions.length === 0) return
    const allowed = new Set(competitionOptions.map(option => option.value))
    setSelectedCompetitions(current => {
      const next = current.filter(value => allowed.has(value))
      return next.length === current.length ? current : next
    })
  }, [competitionOptions, page.competitions.length])

  useEffect(() => {
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setLoading(true)
      setError('')
      const params = new URLSearchParams({ date: day, pageSize: '100' })
      if (competitionKey) params.set('competitionId', competitionKey)
      if (team.trim()) params.set('team', team.trim())
      if (sportKey) params.set('sport', sportKey)
      if (language) params.set('language', language)
      if (quality) params.set('quality', quality)
      try {
        const response = await authFetch(`/api/v1/sports/fixtures?${params}`, { signal: controller.signal })
        if (!response.ok) throw new Error('Could not load fixtures.')
        const data = await response.json() as FixturePage
        if (!controller.signal.aborted) setPage(data)
      } catch (caught) {
        if (controller.signal.aborted) return
        setError(caught instanceof Error ? caught.message : 'Could not load fixtures.')
      } finally {
        if (!controller.signal.aborted) setLoading(false)
      }
    }, team ? 250 : 0)
    return () => { window.clearTimeout(timer); controller.abort() }
  }, [day, competitionKey, team, sportKey, language, quality, reloadVersion])

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 30000)
    return () => window.clearInterval(timer)
  }, [])

  const toggleSportFilter = (value: string) => {
    setSelectedSports(current => current.includes(value)
      ? current.filter(sport => sport !== value)
      : [...current, value])
  }

  const clearSportFilter = () => setSelectedSports([])

  const toggleCompetitionFilter = (value: string) => {
    setSelectedCompetitions(current => current.includes(value)
      ? current.filter(id => id !== value)
      : [...current, value])
  }

  const clearCompetitionFilter = () => setSelectedCompetitions([])

  const sync = async () => {
    setSyncing(true)
    setSyncMessage('')
    setSyncError('')
    try {
      const response = await authFetch('/api/v1/sports/sync', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ date: day })
      })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { detail?: string; title?: string } | null
        throw new Error(problem?.detail ?? problem?.title ?? 'Could not synchronise fixtures.')
      }
      const result = await response.json() as SyncResult
      if (!result.providerConfigured) {
        setSyncMessage('No football data provider is configured. Add an API key to import fixtures.')
      } else {
        setSyncMessage(`Synced ${result.fixtureCount} fixtures for ${dayLabel(day).toLocaleLowerCase()} and matched ${result.broadcastCount} broadcasts.`)
        setReloadVersion(version => version + 1)
      }
    } catch (caught) {
      setSyncError(caught instanceof Error ? caught.message : 'Could not synchronise fixtures.')
    } finally {
      setSyncing(false)
    }
  }

  const resetFilters = () => {
    setSelectedCompetitions([])
    setTeam('')
    setSelectedSports([])
    setLanguage('')
    setQuality('')
  }

  const toggleFixture = (fixtureId: number) => {
    setExpandedFixtures(current => {
      const next = new Set(current)
      if (next.has(fixtureId)) next.delete(fixtureId)
      else next.add(fixtureId)
      return next
    })
  }

  useEffect(() => { setExpandedFixtures(new Set()) }, [day])

  const groups = useMemo(() => {
    const byCompetition = new Map<string, { name: string; sport: string; fixtures: FixtureSummary[] }>()
    for (const fixture of page.items) {
      const key = fixture.competitionName || 'Other'
      const existing = byCompetition.get(key)
      if (existing) existing.fixtures.push(fixture)
      else byCompetition.set(key, { name: key, sport: fixture.sport || 'Soccer', fixtures: [fixture] })
    }
    return [...byCompetition.values()].sort((a, b) => {
      const followed = Number(followedSports.includes(b.sport)) - Number(followedSports.includes(a.sport))
      return followed || compareCompetitions(a.name, b.name)
    })
  }, [page.items, followedSports])

  const filtersActive = Boolean(selectedCompetitions.length > 0 || team || selectedSports.length > 0 || language || quality)
  const today = utcDateKey()
  const broadcastCount = page.items.reduce((count, fixture) => count + fixture.broadcasts.length, 0)
  const isToday = day === today

  return (
    <section className="sport-page" aria-label="Sports">
      <header className="sport-page-header">
        <div>
          <p className="sport-eyebrow">SPORTS</p>
          <h1>What's on {isToday ? 'today' : dayLabel(day).toLocaleLowerCase()}.</h1>
          <p className="sport-subtitle">Football, golf, motorsport and more, matched to your provider EPG so the channels listed are the ones actually showing it.</p>
        </div>
        {isAdmin && <button type="button" className="sport-sync" onClick={() => void sync()} disabled={syncing}>
          {syncing ? 'Syncing…' : 'Sync fixtures'} <span aria-hidden="true">↻</span>
        </button>}
      </header>

      <div className="sport-daybar" aria-label="Choose a day">
        <button type="button" className="sport-daystep" onClick={() => setDay(addDays(day, -1))} aria-label="Previous day">‹</button>
        <div className="sport-daycurrent">
          <span className="sport-dayname">{dayLabel(day)}</span>
          <span className="sport-daydate">{daySubLabel(day)}</span>
        </div>
        <button type="button" className="sport-daystep" onClick={() => setDay(addDays(day, 1))} aria-label="Next day">›</button>
        {!isToday && <button type="button" className="sport-today" onClick={() => setDay(today)}>Today</button>}
        <label className="sport-datepick">
          <span className="sr-only">Jump to date</span>
          <input type="date" value={day} onChange={event => { if (event.target.value) setDay(event.target.value) }} />
        </label>
        <div className="sport-daymeta" aria-live="polite">
          {loading ? 'Loading…' : `${page.totalCount} match${page.totalCount === 1 ? '' : 'es'}${broadcastCount > 0 ? ` · ${broadcastCount} broadcast${broadcastCount === 1 ? '' : 's'}` : ''}`}
        </div>
      </div>

      <div className="sport-filters" aria-label="Fixture filters">
        <label className="sport-search">
          <span className="smart-label">Team</span>
          <input type="search" placeholder="Search a team" value={team} onChange={event => setTeam(event.target.value)} />
        </label>
        <SmartMultiSelect
          label="Sport"
          noun="sports"
          selected={selectedSports}
          placeholder="All sports"
          options={page.sports.map(value => ({ value, label: value }))}
          onToggle={toggleSportFilter}
          onClear={clearSportFilter}
        />
        <SmartMultiSelect
          label="Competition"
          noun="competitions"
          selected={selectedCompetitions}
          placeholder="All competitions"
          options={competitionOptions}
          onToggle={toggleCompetitionFilter}
          onClear={clearCompetitionFilter}
        />
        <SmartSelect
          label="Language"
          value={language}
          placeholder="Any language"
          options={page.languages.map(value => ({ value, label: value }))}
          onChange={setLanguage}
        />
        <SmartSelect
          label="Quality"
          value={quality}
          placeholder="Any quality"
          options={page.qualities.map(value => ({ value, label: value }))}
          onChange={setQuality}
        />
        <button type="button" className="sport-clear" onClick={resetFilters} disabled={!filtersActive}>Clear</button>
      </div>

      {syncMessage && <p className="sport-notice" role="status">{syncMessage}</p>}
      {syncError && <p className="sport-error" role="alert">{syncError}</p>}
      {error && <p className="sport-error" role="alert">{error}</p>}

      {loading && page.items.length === 0 && <p className="sport-loading" role="status">Loading fixtures…</p>}

      {!loading && !error && page.totalCount === 0 && <div className="sport-empty">
        <strong>No matches {isToday ? 'today' : `on ${dayLabel(day).toLocaleLowerCase()}`}</strong>
        <span>{filtersActive ? 'Clear the filters or try another day.' : isAdmin ? 'Sync this day to import fixtures, or pick another day from the calendar.' : 'Pick another day from the calendar, or check back later.'}</span>
        <div className="sport-empty-actions">
          {isAdmin && <button type="button" className="sport-cta" onClick={() => void sync()} disabled={syncing}>{syncing ? 'Syncing…' : 'Sync this day'}</button>}
          {!isToday && <button type="button" className="sport-cta ghost" onClick={() => setDay(today)}>Back to today</button>}
        </div>
      </div>}

      {page.items.length > 0 && <div className="sport-schedule">
        {groups.map(group => {
          const sportFollowing = followedSports.includes(group.sport)
          return <section className="sport-group" key={group.name} aria-label={group.name}>
            <h2 className="sport-group-title">
              <span className="sport-group-name">{group.name}</span>
              <span className="sport-group-meta">{group.fixtures.length} match{group.fixtures.length === 1 ? '' : 'es'}</span>
              <button
                type="button"
                className={`sport-sport-follow ${sportFollowing ? 'is-following' : ''}`}
                aria-pressed={sportFollowing}
                title={`${sportFollowing ? 'Unfollow' : 'Follow'} ${group.sport}`}
                onClick={() => onToggleSport(group.sport)}
              >{sportFollowing ? '★' : '☆'} <span>{group.sport}</span></button>
            </h2>
            <ul className="sport-rows">
              {group.fixtures.map(fixture => {
                const currentStatus = effectiveFixtureStatus(fixture, now)
                const state = statusClass(currentStatus)
                const { live, soon, diff } = kickoffState(fixture, currentStatus, now)
                const hasScore = fixture.homeScore !== null && fixture.awayScore !== null
                const label = statusLabel(currentStatus)
                const homeTeam = fixture.homeTeam
                const awayTeam = fixture.awayTeam
                const homeFollowing = homeTeam !== null && followedTeams.some(item => item.id === homeTeam.id)
                const awayFollowing = awayTeam !== null && followedTeams.some(item => item.id === awayTeam.id)
                const dateOnly = fixture.hasExactStartTime === false
                const broadcastStarts = fixture.broadcasts
                  .map(broadcast => new Date(broadcast.startUtc).getTime())
                  .filter(time => Number.isFinite(time))
                const guideStart = broadcastStarts.length > 0
                  ? new Date(Math.min(...broadcastStarts)).toISOString()
                  : null
                const scheduledTime = /T(\d{2}):(\d{2})/.exec(fixture.scheduledAtUtc)
                const hasSessionStart = dateOnly && scheduledTime !== null &&
                  (scheduledTime[1] !== '00' || scheduledTime[2] !== '00')
                const displayedStart = hasSessionStart ? fixture.scheduledAtUtc : guideStart
                return <li className={`sport-row ${live ? 'is-live' : ''} ${soon ? 'is-soon' : ''}`} key={fixture.id}>
                  <div className="sport-row-time">
                    <strong>{dateOnly ? (displayedStart ? formatTime(displayedStart) : 'TBC') : formatTime(fixture.scheduledAtUtc)}</strong>
                    {dateOnly && <span className="sport-time-note">{hasSessionStart ? 'Session time' : guideStart ? 'Guide time' : 'Time TBC'}</span>}
                    {label && <span className={`sport-status ${state}`}>{live && <i aria-hidden="true" />}{label}</span>}
                    {soon && <span className="sport-status soon">{soonLabel(diff)}</span>}
                  </div>

                  {homeTeam && awayTeam
                    ? <div className="sport-row-teams">
                      <span className="sport-row-team">
                        <TeamBadge team={homeTeam} />
                        <span className="sport-team-name">{homeTeam.name}</span>
                        <FollowButton team={homeTeam} following={homeFollowing} onToggle={() => onToggleFollow(homeTeam)} />
                      </span>
                      <span className="sport-row-versus" aria-hidden="true">v</span>
                      <span className="sport-row-team away">
                        <FollowButton team={awayTeam} following={awayFollowing} onToggle={() => onToggleFollow(awayTeam)} />
                        <span className="sport-team-name">{awayTeam.name}</span>
                        <TeamBadge team={awayTeam} />
                      </span>
                    </div>
                    : <div className="sport-row-event">
                      <span className="sport-event-name">{fixture.name ?? fixture.competitionName}</span>
                      {fixture.venue && <span className="sport-event-venue">{fixture.venue}</span>}
                      {fixture.sessions && fixture.sessions.length > 1 &&
                        <span className="sport-event-sessions">
                          {fixture.sessions.map(session => sessionTimeLabel(session)).join(' · ')}
                        </span>}
                    </div>}

                  {hasScore && <div className="sport-row-score" aria-label={`${fixture.homeScore} to ${fixture.awayScore}`}>
                    {fixture.homeScore}<span>–</span>{fixture.awayScore}
                  </div>}

                  <EventBell
                    type="SportsEventStart"
                    entityId={fixture.id}
                    label={homeTeam && awayTeam ? `${homeTeam.name} v ${awayTeam.name}` : fixture.name ?? fixture.competitionName}
                  />

                  <div className={`sport-row-broadcasts ${fixture.broadcasts.length === 0 ? 'is-empty' : ''}`}>
                    <BroadcastList
                      broadcasts={fixture.broadcasts}
                      expanded={expandedFixtures.has(fixture.id)}
                      favoriteCategories={favoriteCategorySet}
                      showTimes={dateOnly}
                      onToggle={() => toggleFixture(fixture.id)}
                      onPlay={onPlay}
                    />
                  </div>
                </li>
              })}
            </ul>
          </section>
        })}
      </div>}
    </section>
  )
}

export default SportPage
