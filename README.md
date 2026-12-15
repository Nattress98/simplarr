# Signal

Signal is a self-hostable IPTV discovery platform. Its first usable slice connects, tests, and saves M3U and Xtream live-TV providers.

## Current slice

- ASP.NET Core 10 API with `/api/v1/health`, `/api/v1/installation`, development OpenAPI, and optional local Identity authentication.
- Common live-channel model, M3U parser for channel number, country, language and catch-up metadata, and Xtream live categories/streams client with stream-format metadata.
- Provider add, edit, remove, list, and connection-test API endpoints, plus a web form that previews channel metadata before saving.
- Provider credentials encrypted with ASP.NET Core Data Protection; channel stream URLs and submitted secrets are excluded from provider-test responses and outgoing HTTP logs.
- xUnit parser/client and provider API tests, opt-in live-provider checks, and authentication integration tests.
- Football fixtures from football-data.org, EPG-derived broadcast matching with configurable confidence thresholds, a sports API, and a sports-first web page.

## Run the API

```powershell
dotnet run --project src/Signal.Api
```

The API creates `data/signal.db` on first launch. Set `SIGNAL_DB_PATH` to choose another SQLite file. A sibling `<database-name>-keys` directory stores the Data Protection key ring; keep it with the database so saved provider credentials remain readable after restarts. If you copy that database out of the container to run locally, set `DataProtection__ApplicationDiscriminator=/app/` (the container's content root) so stored credentials still decrypt. The `/api/v1/health` endpoint checks the database connection, and `/api/v1/installation` reads the saved installation settings.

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

Run the production image published by CI:

```powershell
docker compose --env-file .env.example pull
docker compose --env-file .env.example up -d
```

Or build it locally:

```powershell
docker compose --env-file .env.example up --build -d
```

Open `http://localhost:8080`. The single image serves the React app and API; SQLite persists in the `signal-data` volume. Set `SIGNAL_IMAGE` to point Compose at a different registry or tag.

`.env` is read by Docker Compose only. Use the double-underscore form for nested settings (for example `Sports__FootballDataApiKey`) so Compose passes them to the container and ASP.NET Core maps them to configuration keys; single underscores do not bind. When running `dotnet run` directly, set the same names in your shell instead.

## Continuous integration

`.github/workflows/ci.yml` runs on pull requests, pushes to `main`, `v*` tags, and manual dispatch. The test job restores the API, runs `dotnet test`, builds the web client, and validates `docker-compose.yml`. The image job then builds `Dockerfile` with Buildx layer caching and, for every run except pull requests, pushes to GitHub Container Registry:

- `ghcr.io/nattress98/simplarr:latest` on the default branch
- branch names, short commit SHAs, and `vX.Y.Z` tags for every build

New GHCR packages are private by default. Make the package public in the repository's package settings, or authenticate before pulling:

```powershell
$env:CR_PAT = 'your-token-with-read-packages'
$env:CR_PAT | docker login ghcr.io -u Nattress98 --password-stdin
```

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

## Sports fixtures and broadcasts

Signal imports football fixtures from [football-data.org](https://www.football-data.org/) and matches provider EPG programmes to those fixtures. Set an API key in the process environment (or your secret manager) to enable fixture imports:

```powershell
$env:Sports__FootballDataApiKey = 'your-football-data-token'
dotnet run --project src/Signal.Api
```

Fixtures synchronise in the background every `Sports__SyncIntervalHours` hours (default 6). The Sports page also exposes **Sync fixtures**, which calls `POST /api/v1/sports/sync` for the selected day (`{ "date": "YYYY-MM-DD" }`); without a body the configured window is used. Without a key the endpoint returns `providerConfigured: false` and the page stays empty; no demo fixtures are injected.

Broadcast matching uses the approved weighting for home team (30), away team (30), timing (20), competition (10) and football context (10). Programmes scoring at least `Sports__ProvisionalMatchThreshold` (75) are stored; scores below `Sports__AutoMatchThreshold` (90) are marked as provisional in API responses and the UI. Every matching channel is returned and listed, ordered by confidence and then stream quality.

Xtream providers are read from the provider's XMLTV guide (`xmltv.php`) in a single request, which covers every channel and avoids per-channel rate limits. When a provider has no XMLTV guide, Signal falls back to per-channel short EPG, deduplicated by EPG channel id and retried on HTTP 429. `Sports__MaxEpgChannels` caps that fallback (default unlimited) and `Sports__EpgRequestConcurrency` controls how many requests run in parallel (default 8). The short-EPG fallback only returns a short forward window, so fixtures further out may have no programmes yet.

Sports endpoints under `/api/v1/sports`:

- `GET /competitions` and `GET /competitions/{id}`
- `GET /teams`, `GET /teams/{id}` and `GET /teams/{id}/fixtures`
- `GET /fixtures`, `GET /fixtures/live` and `GET /fixtures/{id}`
- `GET /fixtures/{id}/broadcasts`
- `GET /search?q=...`
- `POST /sync`

Sports tables store channel references and programme metadata, never stream URLs. Playback still resolves through `GET /api/v1/channels/{id}/play`, so credentials are not copied into fixture or broadcast responses.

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

## Playback troubleshooting

Signal plays provider streams directly in the browser and never proxies or transcodes them on the server, so playback depends on the browser's own codec support. UHD feeds commonly use HEVC video with Dolby Digital Plus (E-AC-3) or Dolby Digital (AC-3) audio. When the browser cannot decode that audio, the player can start an optional client-side compatibility layer: it reads the provider stream directly, copies the video packets unchanged, decodes AC-3/E-AC-3 with a WebAssembly decoder, re-encodes the audio as AAC (or Opus), and feeds the result to the video element through Media Source Extensions. A small status line beneath the player reports what the layer is doing.

The layer starts only after the native player reports unsupported Dolby audio, so channels that already work are unaffected. It needs Media Source Extensions, Web Workers with WebAssembly support, and a provider that allows browser (CORS) access to the stream. Because conversion runs slightly behind real time at first, the player waits until about five seconds of converted media is buffered before it starts, so the spinner can hold for a few seconds; an overlay explains that audio transcoding is the reason for the delay. If the cushion does not fill within eight seconds the player starts with whatever is available. If the layer cannot start, the player returns to native playback and keeps the usual no-audio warning. If the browser also cannot play the channel's video inside MP4 (for example HEVC on a device without HEVC support), the layer falls back rather than re-encoding video; the warning under the player includes the browser's reason. UHD feeds are the most likely to use HEVC, so the FHD/HD quality of the same channel is usually the best fallback when HEVC is unavailable.

The layer is enabled by default. Disable it for a build with `VITE_AUDIO_COMPAT=off`, or for one browser with `localStorage.setItem('signal:audio-compat', 'off')` followed by a reload.

The layer uses Mediabunny and its AC-3 decoder and AAC encoder packages (`mediabunny`, `@mediabunny/ac3`, `@mediabunny/aac-encoder`), all MPL-2.0. The decoder and encoder packages use WebAssembly builds of FFmpeg components, so review the FFmpeg LGPL terms and Mediabunny's MPL-2.0 obligations before commercial distribution. If you deploy a Content-Security-Policy, allow `blob:` workers and WebAssembly (`'wasm-unsafe-eval'`); the codec workers are created from blob URLs.

Live HLS and MPEG-TS playback keep a few seconds of extra buffer to absorb provider jitter. Persistent stuttering usually indicates provider network problems rather than a player setting.

## Scope

Provider sync, channel persistence, playback, and sports fixture/broadcast discovery are implemented. Signal never proxies or relays video; it only resolves a provider stream URL for direct client playback.
