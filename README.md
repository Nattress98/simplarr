# Signal

Signal is a self-hostable IPTV discovery platform. The implementation is starting with a provider parsing vertical slice.

## Current slice

- ASP.NET Core 10 API with `/api/v1/health`, `/api/v1/installation`, development OpenAPI, and optional local Identity authentication.
- Common live-channel model, M3U parser for channel number, country, language and catch-up metadata, and Xtream live categories/streams client with stream-format metadata.
- xUnit provider parser/client tests, opt-in live-provider checks, and authentication integration tests.

## Run the API

```powershell
dotnet run --project src/Signal.Api
```

The API creates `data/signal.db` on first launch. Set `SIGNAL_DB_PATH` to choose another SQLite file. The `/api/v1/health` endpoint checks the database connection, and `/api/v1/installation` reads the saved installation settings.

## Run the web app

In separate terminals, run the API command above and:

```powershell
cd apps/web
npm ci
npm run dev
```

Vite proxies `/api` requests to the local API. Open the address printed by Vite (normally `http://localhost:5173`).

## Run with Docker Compose

Development runs the API and web app with hot reload:

```powershell
docker compose --env-file .env.example -f docker-compose.dev.yml up
```

Open `http://localhost:5173`. The API listens on `http://localhost:5272` and its SQLite file persists in a named volume.

Build and run the production image:

```powershell
docker compose --env-file .env.example up --build -d
```

Open `http://localhost:8080`. The single image serves the React app and API; SQLite persists in the `signal-data` volume.

## Local authentication

Authentication and local registration are off by default. The API exposes registration, login, refresh, logout, current-user, password-change, and administrator-only user-list endpoints under `/api/v1/auth`. Identity hashes passwords; Signal stores only hashes of short-lived access tokens and rotating refresh tokens. Revoking a session invalidates its access and refresh tokens.

To enable authentication in a local PowerShell session:

```powershell
$env:Authentication__Enabled = 'true'
$env:Authentication__LocalRegistrationEnabled = 'false'
dotnet run --project src/Signal.Api
```

The first account registered at `/api/v1/auth/register` becomes the administrator, even while local registration is disabled. Signal records that one-time setup so concurrent signups cannot claim multiple administrator accounts. Later registrations are blocked unless `Authentication__LocalRegistrationEnabled` is `true`; those accounts receive the regular user role. The first password must satisfy the Identity policy (12 characters, with uppercase, lowercase, number, and symbol).

Use the same two environment settings before running the Docker Compose command. For unattended deployments, `SIGNAL_ADMIN_EMAIL` and `SIGNAL_ADMIN_PASSWORD` remain an optional administrator bootstrap path; keep those values in your secret manager or process environment, not in source control.

## Run parser tests

```powershell
dotnet test tests/Signal.Tests
```

Live provider checks return without making network requests when their settings are absent. For a live M3U URL:

```powershell
$env:SIGNAL_M3U_URL = 'https://provider.example/playlist.m3u'
dotnet test tests/Signal.Tests --filter FullyQualifiedName~LiveProviderValidationTests
```

For Xtream credentials:

```powershell
$env:SIGNAL_XTREAM_URL = 'https://provider.example:port'
$env:SIGNAL_XTREAM_USERNAME = 'your-username'
$env:SIGNAL_XTREAM_PASSWORD = 'your-password'
dotnet test tests/Signal.Tests --filter FullyQualifiedName~LiveProviderValidationTests
```

Use your provider's base server URL for Xtream. Credentials and credential-bearing playlist URLs are read only from process environment variables and are not written to files by these tests. Clear the variables after use with `Remove-Item Env:SIGNAL_*` (or close the shell).

### Provider hostname troubleshooting

If a live check reports `No such host is known`, it failed during DNS lookup, before parsing the playlist or Xtream response. Check only the hostname (these commands do not print URL paths or credentials):

```powershell
if ($env:SIGNAL_XTREAM_URL) { Resolve-DnsName (([uri]$env:SIGNAL_XTREAM_URL).DnsSafeHost) }
if ($env:SIGNAL_M3U_URL) { Resolve-DnsName (([uri]$env:SIGNAL_M3U_URL).DnsSafeHost) }
```

If resolution fails, verify the provider's current server/playlist host and that your machine's DNS or VPN can resolve it. If it resolves, retry the tests; an HTTP response error then points to the URL, credentials, or provider endpoint instead.

## Scope

This is an incremental implementation. The web client, persistence, sync workflow, and production deployment remain future slices. Provider stream URLs are returned as data only; Signal must never proxy or relay video.
