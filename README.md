# Signal

Signal is a self-hostable IPTV discovery platform. Its first usable slice connects, tests, and saves M3U and Xtream live-TV providers.

## Current slice

- ASP.NET Core 10 API with `/api/v1/health`, `/api/v1/installation`, development OpenAPI, and optional local Identity authentication.
- Common live-channel model, M3U parser for channel number, country, language and catch-up metadata, and Xtream live categories/streams client with stream-format metadata.
- Provider add, edit, remove, list, and connection-test API endpoints, plus a web form that previews channel metadata before saving.
- Provider credentials encrypted with ASP.NET Core Data Protection; channel stream URLs and submitted secrets are excluded from provider-test responses and outgoing HTTP logs.
- xUnit parser/client and provider API tests, opt-in live-provider checks, and authentication integration tests.

## Run the API

```powershell
dotnet run --project src/Signal.Api
```

The API creates `data/signal.db` on first launch. Set `SIGNAL_DB_PATH` to choose another SQLite file. A sibling `<database-name>-keys` directory stores the Data Protection key ring; keep it with the database so saved provider credentials remain readable after restarts. The `/api/v1/health` endpoint checks the database connection, and `/api/v1/installation` reads the saved installation settings.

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

## Add an IPTV provider

Open the web app and choose **Add provider**. For M3U, enter the full playlist URL. For Xtream, enter the server URL, username, and password. Choose **Test connection** to preview up to five channel names and categories; save is enabled only after a successful test. Saved credentials are encrypted in SQLite and never returned by the provider API. Do not include stream URLs in bug reports or logs.

When authentication is enabled, sign in as the initial administrator to manage providers. With authentication disabled, the instance uses the local shared-workspace model.

## Run parser and API tests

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

Provider sync and channel persistence are the next slice. Provider stream URLs are returned to the client only for later playback resolution; Signal must never proxy or relay video.
