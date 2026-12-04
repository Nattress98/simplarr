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
  homeTeam: { name: string }
  awayTeam: { name: string }
  scheduledAtUtc: string
  status: string
}

type HomeDashboardProps = {
  accessToken: string
  favoriteCategories: string[]
  followedTeams: HomeTeam[]
  reloadVersion: number
  syncing: boolean
  onPlay: (channel: HomeChannel) => void
  onOpenCategory: (category: string) => void
  onOpenTeam: (team: HomeTeam) => void
  onToggleFollow: (team: HomeTeam) => void
  onSync: () => void
}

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
  accessToken, favoriteCategories, followedTeams, reloadVersion, syncing,
  onPlay, onOpenCategory, onOpenTeam, onToggleFollow, onSync,
}: HomeDashboardProps) {
  const [channels, setChannels] = useState<HomeChannel[]>([])
  const [programmes, setProgrammes] = useState<Record<number, EpgProgram[]>>({})
  const [teamFixtures, setTeamFixtures] = useState<Record<number, HomeFixture | null>>({})
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [now, setNow] = useState(() => Date.now())

  const headers = useMemo(() => accessToken ? { Authorization: `Bearer ${accessToken}` } : undefined, [accessToken])
  const teamKey = followedTeams.map(team => team.id).join(',')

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
        const response = await fetch('/api/v1/channels?favorites=true&pageSize=8', { headers, signal: controller.signal })
        if (!response.ok) throw new Error('Could not load favourite channels.')
        const data = await response.json() as { items: HomeChannel[] }
        if (!active) return
        setChannels(data.items)
        const entries = await Promise.all(data.items.map(async channel => {
          try {
            const guide = await fetch(`/api/v1/channels/${channel.id}/epg`, { headers, signal: controller.signal })
            if (!guide.ok) return [channel.id, [] as EpgProgram[]] as const
            return [channel.id, await guide.json() as EpgProgram[]] as const
          } catch {
            return [channel.id, [] as EpgProgram[]] as const
          }
        }))
        if (active) setProgrammes(Object.fromEntries(entries))
      } catch (caught) {
        if (active && !controller.signal.aborted) setError(caught instanceof Error ? caught.message : 'Could not load your dashboard.')
      } finally {
        if (active) setLoading(false)
      }
    }
    void load()
    return () => { active = false; controller.abort() }
  }, [headers, reloadVersion])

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

  return <section className="home-dash" aria-label="Your favourites">
    <div className="dash-grid">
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

      <article className="dash-card dash-categories">
        <header className="dash-head">
          <div><p className="dash-eyebrow">SHORTCUTS</p><h2>Favourite categories</h2></div>
        </header>
        {favoriteCategories.length > 0
          ? <div className="dash-chips">{favoriteCategories.map(category => <button type="button" className="dash-chip" key={category} onClick={() => onOpenCategory(category)}>
            <span>{category}</span><span aria-hidden="true">→</span>
          </button>)}</div>
          : <p className="dash-empty">Star a category in the Live TV filter to pin a shortcut here.</p>}
        <button type="button" className="dash-secondary" onClick={() => onOpenCategory('')}>Browse all channels</button>
      </article>

      <article className="dash-card dash-teams">
        <header className="dash-head">
          <div><p className="dash-eyebrow">FOLLOWED TEAMS</p><h2>Next up</h2></div>
        </header>
        {followedTeams.length > 0
          ? <ul className="dash-team-list">{followedTeams.map(team => {
            const fixture = teamFixtures[team.id] ?? null
            return <li className="dash-team" key={team.id}>
              <button type="button" className="dash-team-open" onClick={() => onOpenTeam(team)} title={`See ${team.name} fixtures`}>
                <Logo url={team.logoUrl} name={team.name} className="dash-team-badge" />
                <span className="dash-team-body">
                  <strong>{team.name}</strong>
                  {fixture
                    ? <><span>{fixture.homeTeam.name} v {fixture.awayTeam.name}</span><span className="dash-next">{fixture.competitionName} · {formatFixtureDate(fixture.scheduledAtUtc)}</span></>
                    : <span className="is-muted">No upcoming fixture</span>}
                </span>
              </button>
              <button type="button" className="dash-unfollow" aria-label={`Unfollow ${team.name}`} title={`Unfollow ${team.name}`} onClick={() => onToggleFollow(team)}>★</button>
            </li>
          })}</ul>
          : <p className="dash-empty">Follow teams from the Sports schedule to see their next match here.</p>}
      </article>
    </div>
  </section>
}

export default HomeDashboard
