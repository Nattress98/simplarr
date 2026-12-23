import { useEffect, useMemo, useState } from 'react'
import './home.css'

export type HomeChannel = {
  id: number
  providerId: number
  providerName: string
  name: string
  originalName: string
  logoUrl: string | null
  category: string | null
  language: string | null
  country: string | null
  channelNumber: string | null
  quality: string | null
  epgChannelId: string | null
  isFavorite: boolean
  lastSeenAtUtc: string
}

export type HomeTeam = {
  id: number
  name: string
  shortName: string | null
  logoUrl: string | null
  country: string | null
}

type EpgProgram = {
  channelId: string
  title: string
  description: string | null
  startUtc: string
  stopUtc: string
  isNow: boolean
}

type HomeFixture = {
  id: number
  competitionName: string
  homeTeam: { name: string } | null
  awayTeam: { name: string } | null
  scheduledAtUtc: string
  status: string
  sport: string
  name: string | null
  venue: string | null
}

type HomeDashboardProps = {
  accessToken: string
  favoriteCategories: string[]
  followedTeams: HomeTeam[]
  followedSports: string[]
  reloadVersion: number
  syncing: boolean
  onPlay: (channel: HomeChannel) => void
  onOpenCategory: (category: string) => void
  onOpenTeam: (team: HomeTeam) => void
  onOpenSport: (sport: string) => void
  onToggleFollow: (team: HomeTeam) => void
  onToggleSport: (sport: string) => void
  onSync: () => void
}

const MAX_CATEGORIES = 6
const CATEGORY_CHANNELS = 3

function formatTime(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
}

function formatFixtureDate(value: string) {
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return ''
  const today = new Date()
  if (date.toDateString() === today.toDateString()) return `Today · ${formatTime(value)}`
  return `${date.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' })} · ${formatTime(value)}`
}

function initial(name: string) {
  return name.trim().charAt(0).toUpperCase() || '?'
}

function fixtureLabel(fixture: HomeFixture) {
  if (fixture.homeTeam && fixture.awayTeam) return `${fixture.homeTeam.name} v ${fixture.awayTeam.name}`
  return fixture.name ?? fixture.competitionName
}

function nowNext(programmes: EpgProgram[], now: number) {
  const sorted = [...programmes].sort((a, b) => Date.parse(a.startUtc) - Date.parse(b.startUtc))
  const current = sorted.find(programme => Date.parse(programme.startUtc) <= now && Date.parse(programme.stopUtc) > now) ?? null
  const next = sorted.find(programme => Date.parse(programme.startUtc) > now) ?? null
  return { current, next }
}

function Logo({ url, name, className }: { url: string | null; name: string; className: string }) {
  return <span className={className}>
    {url
      ? <img src={url} alt="" loading="lazy" onError={event => { event.currentTarget.style.display = 'none' }} />
      : <span aria-hidden="true">{initial(name)}</span>}
  </span>
}

function HomeDashboard({
  accessToken, favoriteCategories, followedTeams, followedSports, reloadVersion, syncing,
  onPlay, onOpenCategory, onOpenTeam, onOpenSport, onToggleFollow, onToggleSport, onSync,
}: HomeDashboardProps) {
  const [channels, setChannels] = useState<HomeChannel[]>([])
  const [recentlyWatched, setRecentlyWatched] = useState<HomeChannel[]>([])
  const [categoryChannels, setCategoryChannels] = useState<Record<string, HomeChannel[]>>({})
  const [programmes, setProgrammes] = useState<Record<number, EpgProgram[]>>({})
  const [teamFixtures, setTeamFixtures] = useState<Record<number, HomeFixture | null>>({})
  const [sportEvents, setSportEvents] = useState<Record<string, HomeFixture | null>>({})
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [now, setNow] = useState(() => Date.now())
  const [recentlyWatchedError, setRecentlyWatchedError] = useState('')

  const headers = useMemo(() => accessToken ? { Authorization: `Bearer ${accessToken}` } : undefined, [accessToken])
  const teamKey = followedTeams.map(team => team.id).join(',')
  const sportKey = followedSports.join(',')
  const categoryKey = favoriteCategories.join('\u0000')
  const categories = favoriteCategories.slice(0, MAX_CATEGORIES)

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 60000)
    return () => window.clearInterval(timer)
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    let active = true
    const load = async () => {
      setLoading(true)
      setError('')
      try {
        const favoritesResponse = await fetch('/api/v1/channels?favorites=true&pageSize=8', { headers, signal: controller.signal })
        if (!favoritesResponse.ok) throw new Error('Could not load favourite channels.')
        const favorites = (await favoritesResponse.json() as { items: HomeChannel[] }).items
        if (!active) return
        setChannels(favorites)

        const categoryEntries = await Promise.all(categories.map(async category => {
          try {
            const params = new URLSearchParams({ category, pageSize: String(CATEGORY_CHANNELS) })
            const response = await fetch(`/api/v1/channels?${params}`, { headers, signal: controller.signal })
            if (!response.ok) return [category, [] as HomeChannel[]] as const
            const data = await response.json() as { items: HomeChannel[] }
            return [category, data.items.slice(0, CATEGORY_CHANNELS)] as const
          } catch {
            return [category, [] as HomeChannel[]] as const
          }
        }))
        if (!active) return
        setCategoryChannels(Object.fromEntries(categoryEntries))

        const unique = new Map<number, HomeChannel>()
        for (const channel of favorites) unique.set(channel.id, channel)
        for (const [, list] of categoryEntries) for (const channel of list) unique.set(channel.id, channel)

        const epgEntries = await Promise.all([...unique.values()].slice(0, 24).map(async channel => {
          try {
            const guide = await fetch(`/api/v1/channels/${channel.id}/epg`, { headers, signal: controller.signal })
            if (!guide.ok) return [channel.id, [] as EpgProgram[]] as const
            return [channel.id, await guide.json() as EpgProgram[]] as const
          } catch {
            return [channel.id, [] as EpgProgram[]] as const
          }
        }))
        if (active) setProgrammes(Object.fromEntries(epgEntries))
      } catch (caught) {
        if (active && !controller.signal.aborted) setError(caught instanceof Error ? caught.message : 'Could not load your dashboard.')
      } finally {
        if (active) setLoading(false)
      }
    }
    void load()
    return () => { active = false; controller.abort() }
  }, [headers, reloadVersion, categoryKey])

  useEffect(() => {
    if (followedTeams.length === 0) {
      setTeamFixtures({})
      return
    }
    const controller = new AbortController()
    let active = true
    const from = new Date().toISOString()
    Promise.all(followedTeams.slice(0, 12).map(async team => {
      try {
        const response = await fetch(`/api/v1/sports/fixtures?teamId=${team.id}&from=${encodeURIComponent(from)}&pageSize=1`, { headers, signal: controller.signal })
        if (!response.ok) return [team.id, null] as const
        const data = await response.json() as { items: HomeFixture[] }
        return [team.id, data.items[0] ?? null] as const
      } catch {
        return [team.id, null] as const
      }
    })).then(entries => { if (active) setTeamFixtures(Object.fromEntries(entries)) })
    return () => { active = false; controller.abort() }
  }, [teamKey, headers])

  useEffect(() => {
    if (followedSports.length === 0) {
      setSportEvents({})
      return
    }
    const controller = new AbortController()
    let active = true
    const from = new Date().toISOString()
    Promise.all(followedSports.slice(0, 8).map(async sport => {
      try {
        const params = new URLSearchParams({ sport, from, pageSize: '1' })
        const response = await fetch(`/api/v1/sports/fixtures?${params}`, { headers, signal: controller.signal })
        if (!response.ok) return [sport, null] as const
        const data = await response.json() as { items: HomeFixture[] }
        return [sport, data.items[0] ?? null] as const
      } catch {
        return [sport, null] as const
      }
    })).then(entries => { if (active) setSportEvents(Object.fromEntries(entries)) })
    return () => { active = false; controller.abort() }
  }, [sportKey, headers])

  useEffect(() => {
    const controller = new AbortController()
    let active = true
    const loadRecentlyWatched = async () => {
      try {
        const response = await fetch('/api/v1/channels/recent/watched', { headers, signal: controller.signal })
        if (!response.ok) throw new Error('Could not load recently watched channels.')
        const data = await response.json() as HomeChannel[]
        const channels = data.slice(0, 6)
        if (active) setRecentlyWatched(channels)
        const epgEntries = await Promise.all(channels.map(async channel => {
          try {
            const guide = await fetch(`/api/v1/channels/${channel.id}/epg`, { headers, signal: controller.signal })
            if (!guide.ok) return [channel.id, [] as EpgProgram[]] as const
            return [channel.id, await guide.json() as EpgProgram[]] as const
          } catch {
            return [channel.id, [] as EpgProgram[]] as const
          }
        }))
        if (active) setProgrammes(current => ({ ...current, ...Object.fromEntries(epgEntries) }))
      } catch (caught) {
        if (active && !controller.signal.aborted) {
          setRecentlyWatchedError(caught instanceof Error ? caught.message : 'Could not load recently watched channels.')
        }
      }
    }
    void loadRecentlyWatched()
    return () => { active = false; controller.abort() }
  }, [headers])

  return <section className="home-dash" aria-label="Your favourites">
    <section className="dash-categories-section" aria-label="Favourite categories">
      <header className="dash-section-head">
        <div>
          <p className="dash-eyebrow">FAVOURITE CATEGORIES</p>
          <h2>What's on right now</h2>
          <p className="dash-section-sub">The first three channels in each category you follow.</p>
        </div>
        <button type="button" className="dash-link" onClick={() => onOpenCategory('')}>All channels</button>
      </header>
      {categories.length > 0
        ? <div className="dash-category-grid">
          {categories.map(category => {
            const list = categoryChannels[category] ?? []
            return <article className="dash-category-card" key={category}>
              <button type="button" className="dash-category-head" onClick={() => onOpenCategory(category)} title={`Open ${category} in Live TV`}>
                <span>{category}</span><span aria-hidden="true">→</span>
              </button>
              {list.length > 0
                ? <ul className="dash-category-channels">
                  {list.map(channel => {
                    const { current } = nowNext(programmes[channel.id] ?? [], now)
                    return <li className="dash-category-channel" key={channel.id}>
                      <Logo url={channel.logoUrl} name={channel.name} className="dash-category-logo" />
                      <div className="dash-category-channel-body">
                        <strong>{channel.name}</strong>
                        <span className={current ? 'dash-now' : 'dash-now is-muted'}>{current ? current.title : (loading ? 'Loading guide…' : 'No guide data')}</span>
                      </div>
                      <button type="button" className="dash-play" onClick={() => onPlay(channel)} aria-label={`Play ${channel.name}`} title={`Play ${channel.name}`}>▶</button>
                    </li>
                  })}
                </ul>
                : <p className="dash-empty">{loading ? 'Loading channels…' : 'No channels in this category.'}</p>}
            </article>
          })}
        </div>
        : <div className="dash-category-empty">
          <p className="dash-empty">Star a category in the Live TV filter to pin it here and see what's on now.</p>
          <button type="button" className="dash-secondary" onClick={() => onOpenCategory('')}>Browse channels</button>
        </div>}
    </section>

    <div className={followedTeams.length > 0 || followedSports.length > 0 ? 'dash-grid' : 'dash-grid dash-grid-wide'}>
      <article className="dash-card dash-channels">
        <header className="dash-head">
          <div><p className="dash-eyebrow">FAVOURITE CHANNELS</p><h2>On your list</h2></div>
          {channels.length > 0 && <button type="button" className="dash-link" onClick={() => onOpenCategory('__favorites')}>See all</button>}
        </header>
        {error && <p className="dash-error" role="alert">{error}</p>}
        {loading && channels.length === 0 && <p className="dash-empty">Loading favourites…</p>}
        {!loading && !error && channels.length === 0 && <div className="dash-empty-block">
          <p className="dash-empty">Star channels in Live TV and they will appear here with what's on now and next.</p>
          <button type="button" className="dash-secondary" onClick={onSync} disabled={syncing}>{syncing ? 'Syncing…' : 'Sync channels'}</button>
        </div>}
        {channels.length > 0 && <ul className="dash-channel-list">
          {channels.map(channel => {
            const { current, next } = nowNext(programmes[channel.id] ?? [], now)
            return <li className="dash-channel" key={channel.id}>
              <Logo url={channel.logoUrl} name={channel.name} className="dash-channel-logo" />
              <div className="dash-channel-body">
                <strong>{channel.name}</strong>
                <span className={`dash-now ${current ? '' : 'is-muted'}`}>{current ? current.title : 'No guide data'}</span>
                {next && <span className="dash-next">Next {formatTime(next.startUtc)} · {next.title}</span>}
              </div>
              <button type="button" className="dash-play" onClick={() => onPlay(channel)} aria-label={`Play ${channel.name}`} title={`Play ${channel.name}`}>▶</button>
            </li>
          })}
        </ul>}
      </article>

      {followedTeams.length > 0 && <article className="dash-card dash-teams">
        <header className="dash-head">
          <div><p className="dash-eyebrow">FOLLOWED TEAMS</p><h2>Next up</h2></div>
        </header>
        <ul className="dash-team-list">{followedTeams.map(team => {
          const fixture = teamFixtures[team.id] ?? null
          return <li className="dash-team" key={team.id}>
            <button type="button" className="dash-team-open" onClick={() => onOpenTeam(team)} title={`See ${team.name} fixtures`}>
              <Logo url={team.logoUrl} name={team.name} className="dash-team-badge" />
              <span className="dash-team-body">
                <strong>{team.name}</strong>
                {fixture
                  ? <><span>{fixtureLabel(fixture)}</span><span className="dash-next">{fixture.competitionName} · {formatFixtureDate(fixture.scheduledAtUtc)}</span></>
                  : <span className="is-muted">No upcoming fixture</span>}
              </span>
            </button>
            <button type="button" className="dash-unfollow" aria-label={`Unfollow ${team.name}`} title={`Unfollow ${team.name}`} onClick={() => onToggleFollow(team)}>★</button>
          </li>
        })}</ul>
      </article>}

      {followedSports.length > 0 && <article className="dash-card dash-sports">
        <header className="dash-head">
          <div><p className="dash-eyebrow">FOLLOWED SPORTS</p><h2>Next up</h2></div>
        </header>
        <ul className="dash-team-list">{followedSports.map(sport => {
          const event = sportEvents[sport] ?? null
          return <li className="dash-team" key={sport}>
            <button type="button" className="dash-team-open" onClick={() => onOpenSport(sport)} title={`See ${sport} events`}>
              <span className="dash-sport-badge" aria-hidden="true">{sport.charAt(0).toUpperCase()}</span>
              <span className="dash-team-body">
                <strong>{sport}</strong>
                {event
                  ? <><span>{fixtureLabel(event)}</span><span className="dash-next">{event.competitionName}{event.venue ? ` · ${event.venue}` : ''} · {formatFixtureDate(event.scheduledAtUtc)}</span></>
                  : <span className="is-muted">No upcoming event</span>}
              </span>
            </button>
            <button type="button" className="dash-unfollow" aria-label={`Unfollow ${sport}`} title={`Unfollow ${sport}`} onClick={() => onToggleSport(sport)}>★</button>
          </li>
        })}</ul>
      </article>}
    </div>

    {recentlyWatched.length > 0 && <article className="dash-card dash-recently-watched">
      <header className="dash-head">
        <div><p className="dash-eyebrow">RECENTLY WATCHED</p><h2>Pick up where you left off</h2></div>
      </header>
      {recentlyWatchedError && <p className="dash-error" role="alert">{recentlyWatchedError}</p>}
      <ul className="dash-channel-list">
        {recentlyWatched.map(channel => {
          const { current, next } = nowNext(programmes[channel.id] ?? [], now)
          return <li className="dash-channel" key={channel.id}>
            <Logo url={channel.logoUrl} name={channel.name} className="dash-channel-logo" />
            <div className="dash-channel-body">
              <strong>{channel.name}</strong>
              <span className={`dash-now ${current ? '' : 'is-muted'}`}>{current ? current.title : 'No guide data'}</span>
              {next && <span className="dash-next">Next {formatTime(next.startUtc)} · {next.title}</span>}
            </div>
            <button type="button" className="dash-play" onClick={() => onPlay(channel)} aria-label={`Play ${channel.name}`} title={`Play ${channel.name}`}>▶</button>
          </li>
        })}
      </ul>
    </article>}
  </section>
}

export default HomeDashboard
