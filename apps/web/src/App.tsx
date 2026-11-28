import { useEffect, useState, type FormEvent } from 'react'
import './App.css'
import './auth.css'

type Installation = {
  name: string
  authenticationEnabled: boolean
  localRegistrationEnabled: boolean
  initialAdminSetupRequired: boolean
}
type ApiState = 'loading' | 'connected' | 'offline'
type AuthScreen = 'off' | 'setup' | 'login' | 'register' | 'authenticated'
type TokenResponse = { accessToken: string; email: string }

function App() {
  const [installation, setInstallation] = useState<Installation | null>(null)
  const [apiState, setApiState] = useState<ApiState>('loading')
  const [authScreen, setAuthScreen] = useState<AuthScreen>('off')
  const [accessToken, setAccessToken] = useState('')
  const [signedInAs, setSignedInAs] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [authMessage, setAuthMessage] = useState('')
  const [authError, setAuthError] = useState('')
  const [authBusy, setAuthBusy] = useState(false)

  useEffect(() => {
    let active = true
    Promise.all([fetch('/api/v1/health'), fetch('/api/v1/installation')])
      .then(async ([health, config]) => {
        if (!health.ok || !config.ok) throw new Error('API unavailable')
        const data = (await config.json()) as Installation
        if (active) {
          setInstallation(data)
          setApiState('connected')
          setAuthScreen(!data.authenticationEnabled ? 'off' : data.initialAdminSetupRequired ? 'setup' : 'login')
        }
      })
      .catch(() => { if (active) setApiState('offline') })
    return () => { active = false }
  }, [])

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
      setPassword('')
      setAuthScreen('login')
      setAuthMessage('Account created. Sign in to continue.')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not create this account.')
    } finally {
      setAuthBusy(false)
    }
  }

  const login = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setAuthBusy(true)
    setAuthError('')
    setAuthMessage('')
    try {
      const response = await fetch('/api/v1/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password }),
      })
      if (!response.ok) throw new Error('Email or password was not accepted.')
      const session = (await response.json()) as TokenResponse
      setAccessToken(session.accessToken)
      setSignedInAs(session.email)
      setPassword('')
      setAuthScreen('authenticated')
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Could not sign in.')
    } finally {
      setAuthBusy(false)
    }
  }

  const logout = async () => {
    await fetch('/api/v1/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${accessToken}` } }).catch(() => undefined)
    setAccessToken('')
    setSignedInAs('')
    setAuthScreen('login')
    setAuthMessage('You have signed out.')
  }

  const authForm = authScreen === 'setup' || authScreen === 'register'
  const isSetup = authScreen === 'setup'

  return (
    <main className="shell">
      <header className="topbar">
        <a className="brand" href="/" aria-label="Signal home"><span className="brand-mark">S</span><span>SIGNAL</span></a>
        <nav aria-label="Main navigation"><a className="active" href="#home">Home</a><a href="#sports">Sports</a><a href="#live">Live TV</a><a href="#guide">Guide</a></nav>
        <div className="profile" aria-label="Local installation">{installation?.name ?? 'Local'}</div>
      </header>
      <section className="hero" id="home">
        <div className="hero-copy">
          <p className="eyebrow"><span className="live-dot" /> YOUR IPTV, IN FOCUS</p>
          <h1>Find the game.<br /><span>Choose your view.</span></h1>
          <p className="intro">Bring your channels together and find every broadcast for the fixtures you follow.</p>
          <a className="primary-button" href="#providers">{authScreen === 'setup' ? 'Create your admin account' : 'Set up a provider'} <span aria-hidden="true">→</span></a>
        </div>
        <div className="match-panel" aria-label="Sports discovery preview">
          <div className="panel-top"><span className="live-label"><i /> LIVE NOW</span><span className="panel-date">TONIGHT · 20:00</span></div>
          <div className="matchup"><div className="team"><span className="team-badge red">M</span><span>Manchester<br />United</span></div><span className="versus">VS</span><div className="team away"><span className="team-badge blue">C</span><span>Chelsea</span></div></div>
          <div className="broadcast"><span className="broadcast-icon">▶</span><span><strong>Broadcasts appear here</strong><small>Connect a provider to explore channels</small></span><span className="broadcast-count">—</span></div>
        </div>
        <div className="hero-glow" />
      </section>
      <section className="connection" id="providers">
        {authScreen === 'off' && <>
          <div className="section-heading"><div><p className="eyebrow">YOUR INSTALLATION</p><h2>Ready when you are</h2></div><span className={`api-status ${apiState}`}><i />{apiState === 'connected' ? 'API connected' : apiState === 'loading' ? 'Connecting…' : 'API unavailable'}</span></div>
          <div className="setup-card"><div className="setup-icon">＋</div><div className="setup-copy"><h3>Connect an IPTV provider</h3><p>Add an M3U playlist or Xtream account to start building your channel library.</p></div><button type="button" className="secondary-button" disabled>Add provider <span aria-hidden="true">→</span></button></div>
        </>}
        {authScreen !== 'off' && <div className="auth-card">
          <div className="auth-heading"><p className="eyebrow">{isSetup ? 'FIRST-RUN SETUP' : authScreen === 'authenticated' ? 'SIGNED IN' : 'LOCAL ACCOUNT'}</p><h2>{isSetup ? 'Create your administrator account' : authScreen === 'authenticated' ? `Welcome, ${signedInAs}` : authForm ? 'Create an account' : 'Sign in to Signal'}</h2><p>{isSetup ? 'The first account becomes the administrator. Public sign-up closes after setup.' : authScreen === 'authenticated' ? 'Your account is ready. You can now add an IPTV provider.' : authForm ? 'Your account is stored on this Signal installation.' : 'Sign in to continue to your private installation.'}</p></div>
          {authForm && <form className="auth-form" onSubmit={register}>
            <label>Email<input autoComplete="email" type="email" required value={email} onChange={event => setEmail(event.target.value)} /></label>
            <label>Password<input autoComplete="new-password" type="password" required minLength={12} value={password} onChange={event => setPassword(event.target.value)} /><small>12+ characters with uppercase, lowercase, number, and symbol.</small></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Creating…' : isSetup ? 'Create admin account' : 'Create account'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'login' && <form className="auth-form" onSubmit={login}>
            <label>Email<input autoComplete="username" type="email" required value={email} onChange={event => setEmail(event.target.value)} /></label>
            <label>Password<input autoComplete="current-password" type="password" required value={password} onChange={event => setPassword(event.target.value)} /></label>
            <button type="submit" className="primary-button" disabled={authBusy}>{authBusy ? 'Signing in…' : 'Sign in'} <span aria-hidden="true">→</span></button>
          </form>}
          {authScreen === 'authenticated' && <button type="button" className="secondary-button auth-logout" onClick={() => void logout()}>Sign out</button>}
          {authError && <p className="auth-error" role="alert">{authError}</p>}
          {authMessage && <p className="auth-message" role="status">{authMessage}</p>}
          {!isSetup && authScreen === 'login' && installation?.localRegistrationEnabled && <button type="button" className="text-button" onClick={() => { setAuthError(''); setAuthScreen('register') }}>Create a local account</button>}
          {authForm && !isSetup && <button type="button" className="text-button" onClick={() => { setAuthError(''); setAuthScreen('login') }}>Back to sign in</button>}
        </div>}
      </section>
      <footer><span>Signal · Self-hosted IPTV discovery</span><span>{installation?.authenticationEnabled ? 'Authentication enabled' : 'Private local installation'}</span></footer>
    </main>
  )
}

async function getErrorMessage(response: Response, fallback: string) {
  const body = await response.json().catch(() => null) as { error?: string; title?: string } | null
  return body?.error ?? body?.title ?? fallback
}

export default App
