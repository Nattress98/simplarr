import { useEffect, useMemo, useState } from 'react'
import './sports.css'

type TeamSummary = {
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
}

type FixtureSummary = {
  id: number
  competitionId: number
  competitionName: string
  homeTeam: TeamSummary
  awayTeam: TeamSummary
  scheduledAtUtc: string
  status: string
  homeScore: number | null
  awayScore: number | null
  broadcasts: SportsBroadcast[]
}

type CompetitionSummary = {
  id: number
  name: string
  code: string | null
  logoUrl: string | null
  region: string | null
  country: string | null
}

type FixturePage = {
  items: FixtureSummary[]
  totalCount: number
  page: number
  pageSize: number
  competitions: CompetitionSummary[]
  languages: string[]
  qualities: string[]
}

type SyncResult = {
  providerConfigured: boolean
  competitionCount: number
  teamCount: number
  fixtureCount: number
  broadcastCount: number
  syncedAtUtc: string
}

const emptyPage: FixturePage = { items: [], totalCount: 0, page: 1, pageSize: 24, competitions: [], languages: [], qualities: [] }
const statuses = ['Scheduled', 'Live', 'Half-time', 'Finished', 'Postponed', 'Cancelled', 'Suspended']

function formatDate(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? 'Date TBC' : date.toLocaleString([], { weekday: 'short', dateStyle: 'medium', timeStyle: 'short' })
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

function confidenceLabel(broadcast: SportsBroadcast) {
  if (!broadcast.isProvisional) return 'Confirmed'
  return broadcast.matchConfidence >= 75 ? 'Likely' : 'Possible'
}

function TeamBadge({ team }: { team: TeamSummary }) {
  return <span className="sport-team-badge" title={team.name}>
    {team.logoUrl
      ? <img src={team.logoUrl} alt="" loading="lazy" onError={event => { event.currentTarget.style.display = 'none' }} />
      : <span aria-hidden="true">{team.name.trim().charAt(0).toUpperCase() || '?'}</span>}
  </span>
}

function SportPage({ accessToken, onPlay }: { accessToken: string; onPlay: (broadcast: SportsBroadcast) => void }) {
  const [page, setPage] = useState<FixturePage>(emptyPage)
  const [pageNumber, setPageNumber] = useState(1)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [reloadVersion, setReloadVersion] = useState(0)

  const [competitionId, setCompetitionId] = useState('')
  const [team, setTeam] = useState('')
  const [status, setStatus] = useState('')
  const [language, setLanguage] = useState('')
  const [quality, setQuality] = useState('')

  const [syncing, setSyncing] = useState(false)
  const [syncMessage, setSyncMessage] = useState('')
  const [syncError, setSyncError] = useState('')

  const headers = useMemo(() => accessToken ? { Authorization: `Bearer ${accessToken}` } : undefined, [accessToken])

  useEffect(() => {
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setLoading(true)
      setError('')
      const params = new URLSearchParams({ page: String(pageNumber), pageSize: '24' })
      if (competitionId) params.set('competitionId', competitionId)
      if (team.trim()) params.set('team', team.trim())
      if (status) params.set('status', status)
      if (language) params.set('language', language)
      if (quality) params.set('quality', quality)
      try {
        const response = await fetch(`/api/v1/sports/fixtures?${params}`, { headers, signal: controller.signal })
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
  }, [pageNumber, competitionId, team, status, language, quality, headers, reloadVersion])

  const sync = async () => {
    setSyncing(true)
    setSyncMessage('')
    setSyncError('')
    try {
      const response = await fetch('/api/v1/sports/sync', { method: 'POST', headers })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { detail?: string; title?: string } | null
        throw new Error(problem?.detail ?? problem?.title ?? 'Could not synchronise fixtures.')
      }
      const result = await response.json() as SyncResult
      if (!result.providerConfigured) {
        setSyncMessage('No football data provider is configured. Add an API key to import fixtures.')
      } else {
        setSyncMessage(`Synced ${result.fixtureCount} fixtures and ${result.broadcastCount} broadcasts.`)
        setReloadVersion(version => version + 1)
      }
    } catch (caught) {
      setSyncError(caught instanceof Error ? caught.message : 'Could not synchronise fixtures.')
    } finally {
      setSyncing(false)
    }
  }

  const resetFilters = () => {
    setCompetitionId('')
    setTeam('')
    setStatus('')
    setLanguage('')
    setQuality('')
    setPageNumber(1)
  }

  const filtersActive = Boolean(competitionId || team || status || language || quality)
  const pageCount = Math.max(1, Math.ceil(page.totalCount / page.pageSize))

  return (
    <section className="sport-page" aria-label="Sports">
      <header className="sport-page-header">
        <div>
          <p className="sport-eyebrow">FOOTBALL</p>
          <h1>Find the match. Pick your broadcast.</h1>
          <p className="sport-subtitle">Fixtures are matched to your provider EPG so you can see every channel carrying each game.</p>
        </div>
        <button type="button" className="sport-sync" onClick={() => void sync()} disabled={syncing}>
          {syncing ? 'Syncing…' : 'Sync fixtures'} <span aria-hidden="true">↻</span>
        </button>
      </header>

      <div className="sport-filters" aria-label="Fixture filters">
        <label>Competition
          <select value={competitionId} onChange={event => { setCompetitionId(event.target.value); setPageNumber(1) }}>
            <option value="">All competitions</option>
            {page.competitions.map(competition => <option key={competition.id} value={competition.id}>{competition.name}</option>)}
          </select>
        </label>
        <label>Team
          <input type="search" placeholder="Search a team" value={team} onChange={event => { setTeam(event.target.value); setPageNumber(1) }} />
        </label>
        <label>Status
          <select value={status} onChange={event => { setStatus(event.target.value); setPageNumber(1) }}>
            <option value="">Any status</option>
            {statuses.map(value => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <label>Language
          <select value={language} onChange={event => { setLanguage(event.target.value); setPageNumber(1) }}>
            <option value="">Any language</option>
            {page.languages.map(value => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <label>Quality
          <select value={quality} onChange={event => { setQuality(event.target.value); setPageNumber(1) }}>
            <option value="">Any quality</option>
            {page.qualities.map(value => <option key={value} value={value}>{value}</option>)}
          </select>
        </label>
        <button type="button" className="sport-clear" onClick={resetFilters} disabled={!filtersActive}>Clear filters</button>
      </div>

      {syncMessage && <p className="sport-notice" role="status">{syncMessage}</p>}
      {syncError && <p className="sport-error" role="alert">{syncError}</p>}
      {error && <p className="sport-error" role="alert">{error}</p>}
      {loading && page.items.length === 0 && <p className="sport-loading" role="status">Loading fixtures…</p>}

      {!loading && !error && page.totalCount === 0 && <div className="sport-empty">
        <strong>No fixtures found</strong>
        <span>{filtersActive ? 'Try clearing the filters or widening the date range.' : 'Sync fixtures to import upcoming matches, or configure a football data provider first.'}</span>
        <button type="button" className="sport-cta" onClick={() => void sync()} disabled={syncing}>{syncing ? 'Syncing…' : 'Sync fixtures'}</button>
      </div>}

      {page.items.length > 0 && <>
        <div className="sport-stats" aria-live="polite">
          <div className="sport-stat"><strong>{page.totalCount.toLocaleString()}</strong><small>Fixtures</small></div>
          <div className="sport-stat"><strong>{page.items.reduce((count, fixture) => count + fixture.broadcasts.length, 0)}</strong><small>Broadcasts on this page</small></div>
        </div>

        <div className="sport-fixture-list">
          {page.items.map(fixture => {
            const live = statusClass(fixture.status) === 'live' || statusClass(fixture.status) === 'half-time'
            const hasScore = fixture.homeScore !== null && fixture.awayScore !== null
            return <article className={`sport-fixture ${live ? 'is-live' : ''}`} key={fixture.id}>
              <div className="sport-fixture-meta">
                <span className="sport-competition">{fixture.competitionName}</span>
                <span className={`sport-status ${statusClass(fixture.status)}`}>{fixture.status}</span>
                <time dateTime={fixture.scheduledAtUtc}>{formatDate(fixture.scheduledAtUtc)}</time>
              </div>

              <div className="sport-fixture-teams">
                <div className="sport-team">
                  <TeamBadge team={fixture.homeTeam} />
                  <span className="sport-team-name">{fixture.homeTeam.name}</span>
                </div>
                <div className="sport-score" aria-label={hasScore ? `${fixture.homeScore} to ${fixture.awayScore}` : 'versus'}>
                  {hasScore ? <><strong>{fixture.homeScore}</strong><span>–</span><strong>{fixture.awayScore}</strong></> : <span className="sport-versus">vs</span>}
                </div>
                <div className="sport-team away">
                  <span className="sport-team-name">{fixture.awayTeam.name}</span>
                  <TeamBadge team={fixture.awayTeam} />
                </div>
              </div>

              <div className="sport-broadcasts">
                <div className="sport-broadcasts-heading">
                  <strong>Broadcasts</strong>
                  <span>{fixture.broadcasts.length === 0 ? 'No EPG match yet' : `${fixture.broadcasts.length} channel${fixture.broadcasts.length === 1 ? '' : 's'}`}</span>
                </div>
                {fixture.broadcasts.length === 0
                  ? <p className="sport-no-broadcast">Sync after the provider guide has loaded to match this fixture to a channel.</p>
                  : <ul className="sport-broadcast-list">
                    {fixture.broadcasts.map(broadcast => <li key={broadcast.id} className="sport-broadcast">
                      <span className="sport-broadcast-logo">
                        {broadcast.logoUrl
                          ? <img src={broadcast.logoUrl} alt="" loading="lazy" onError={event => { event.currentTarget.style.display = 'none' }} />
                          : <span aria-hidden="true">{broadcast.channelName.trim().charAt(0).toUpperCase() || 'TV'}</span>}
                      </span>
                      <span className="sport-broadcast-info">
                        <strong>{broadcast.channelName}</strong>
                        <small>{broadcast.providerName}{broadcast.programmeTitle ? ` · ${broadcast.programmeTitle}` : ''}</small>
                      </span>
                      <span className="sport-broadcast-tags">
                        {broadcast.language && <span>{broadcast.language}</span>}
                        {broadcast.quality && <span>{broadcast.quality}</span>}
                        <span className={`sport-confidence ${broadcast.isProvisional ? '' : 'confirmed'}`} title={`Match confidence ${broadcast.matchConfidence}`}>{confidenceLabel(broadcast)}</span>
                      </span>
                      <button type="button" className="sport-watch" onClick={() => onPlay(broadcast)} aria-label={`Watch ${fixture.homeTeam.name} versus ${fixture.awayTeam.name} on ${broadcast.channelName}`}>
                        <span aria-hidden="true">▶</span> Watch
                      </button>
                    </li>)}
                  </ul>}
              </div>

              <div className="sport-fixture-footer">
                <span>Kick-off {formatTime(fixture.scheduledAtUtc)}</span>
                <span>{fixture.broadcasts.length > 0 ? `${fixture.broadcasts.length} broadcast${fixture.broadcasts.length === 1 ? '' : 's'} matched from EPG` : 'Awaiting EPG match'}</span>
              </div>
            </article>
          })}
        </div>

        <div className="sport-pagination">
          <button type="button" disabled={pageNumber <= 1} onClick={() => setPageNumber(pageNumber - 1)}>Previous</button>
          <span>Page {pageNumber} of {pageCount}</span>
          <button type="button" disabled={pageNumber >= pageCount} onClick={() => setPageNumber(pageNumber + 1)}>Next</button>
        </div>
      </>}
    </section>
  )
}

export default SportPage
