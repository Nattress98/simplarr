# Sports implementation status

## Implemented

### Data model
- `Competition`, `Team`, `Fixture` entities keyed by `ExternalId` for idempotent sync.
- `Broadcast` entity linking a fixture to a channel with programme title, start/end, confidence.
- No stream URLs stored in sports tables; playback remains `GET /api/v1/channels/{id}/play`.

### External fixtures
- `ISportsDataProvider` returns provider-neutral `ExternalCompetition`, `ExternalTeam`, `ExternalFixture` records.
- `FootballDataApi` calls football-data.org v4 `/v4/matches` with `X-Auth-Token`.
- Config section `Sports` (`Sports__FootballDataApiKey`, `FootballDataBaseUrl`, `SyncIntervalHours`, `DaysAhead`, `DaysBehind`, thresholds, `BackgroundSyncEnabled`).
- No key means no fixtures are imported and `/sports/sync` returns `providerConfigured: false`.

### EPG matching
- `ProviderEpgCatalog` reads sports-like channels, loads the provider XMLTV guide (M3U or Xtream `xmltv.php`), and falls back to Xtream short EPG only when the guide is unavailable or empty.
- XMLTV parsing ignores the external `DOCTYPE`, filters to the sync window and the channels' EPG ids, and maps one programme to every channel sharing that EPG id.
- `SportsBroadcastMatcher` scores home (30), away (30), timing (20), competition (10), context (10).
- Broadcasts at or above `ProvisionalMatchThreshold` (75) are stored; `IsProvisional` is true below `AutoMatchThreshold` (90).
- Team name normalisation handles accents, `FC`/`AFC`/club suffixes and `Utd` → `United`.

### Sync
- `SportsSyncService` upserts competitions/teams/fixtures and replaces broadcasts for the window.
- `SportsSyncBackgroundService` runs every `SyncIntervalHours`, creating a DI scope per run.
- Sync runs are serialised, so the background service and the manual endpoint cannot replace each other's broadcasts.
- `POST /api/v1/sports/sync` triggers a manual sync; `{ "date": "YYYY-MM-DD" }` fetches just that UTC day, `{ fromUtc, toUtc }` fetches a range, and an empty body uses the configured window.

### Broadcast coverage
- Xtream providers are read from the single `xmltv.php` guide, which covers all channels and avoids the short-EPG endpoint's HTTP 429 rate limit.
- When the guide is unavailable, the short-EPG fallback deduplicates by EPG channel id, retries HTTP 429 with exponential backoff, and uses `Sports:EpgRequestConcurrency` parallel requests (default 8). `Sports:MaxEpgChannels` caps that fallback only.
- Every matching channel is stored and returned; the schedule lists all of them, with favourite channels first, then favourite categories, then best confidence and quality.
- The short-EPG fallback only exposes a short forward window, so distant fixtures legitimately have no programmes there; the XMLTV guide does not have that limitation.

### API
- `GET /api/v1/sports/competitions[/{id}]`
- `GET /api/v1/sports/teams[/{id}]`, `GET /api/v1/sports/teams/{id}/fixtures`
- `GET /api/v1/sports/fixtures`, `/fixtures/live`, `/fixtures/{id}`
- `GET /api/v1/sports/fixtures/{id}/broadcasts`
- `GET /api/v1/sports/search?q=...`
- Fixture filters: `date` (single UTC day, defaults to today), `competitionId`, `teamId`, `team`, `status`, `live`, `from`, `to`, `language`, `quality`.

### Frontend
- `apps/web/src/sports.tsx` is a day-by-day schedule: prev/next day steps, a Today shortcut, a date picker, and per-day sync.
- Fixtures are grouped by competition with kickoff time, team badges, score/status and a full-width stream section below the match row.
- The stream section previews three distinct channels with full names and expands in place to show every matched stream; expanded items use a responsive grid and favourite channels carry a star.
- Favourite channels (stored on the channel) sort first, then channels in a favourite category (`signal.favoriteCategories` in `localStorage`), then the API's confidence/quality order.
- Competitions are grouped Premier League → internationals → Champions League → Europa/Conference/FA Cup → Championship → La Liga → everything else alphabetically; the competition filter uses the same order.
- Filters: competition, team search, language, quality. The status filter was removed.
- Fixtures live now use the red live treatment; fixtures within 15 minutes of kickoff use an amber "In Nm" treatment. A 30-second ticker keeps both current.
- Each team has a follow star; followed teams persist in `signal.followedTeams` (`localStorage`).
- Broadcast buttons open the existing player through `App.tsx`; provisional matches use a dashed chip.

### Home dashboard
- `apps/web/src/home.tsx` renders when at least one provider exists and the user can use the app.
- Favourite channels show the current and next programme from `/api/v1/channels/{id}/epg`, with a play button.
- Favourite category chips open Live TV with the category preselected.
- Followed teams show their next fixture from `/api/v1/sports/fixtures?teamId=...&from=...` and open the Sports schedule filtered to that team.

### Tests
- `tests/Signal.Tests/Sports/SportsBroadcastMatcherTests.cs`
- `tests/Signal.Tests/Sports/FootballDataApiTests.cs`
- `tests/Signal.Tests/Sports/SportsApiTests.cs`
- `tests/Signal.Tests/Sports/TheSportsDbApiTests.cs`

Run: `dotnet test tests/Signal.Tests` and `npm run build` in `apps/web`.

## Live validation (2026-12-03)

Run against football-data.org plus a real Xtream provider on a scratch database; credentials came from the gitignored `.env` and were loaded into the process environment only.

- Fixture sync: 130 fixtures, 187 teams, 10 competitions in ~2s; `providerConfigured: true`.
- Provider sync: 21,874 channels imported in ~11s.
- Sports sync with EPG: 6 broadcasts across 3 fixtures in ~13s.
  - Tottenham v Fulham (live): 3 broadcasts, best `FR ★ CANAL+ PREMIER LEAGUE FHD` at 100 (auto).
  - Bayern v Paderborn: 2 broadcasts, best `FR ★ BEIN SPORTS 3 SD` at 100.
  - Sheffield United v West Ham: 1 broadcast, `VIP ★ SKY SPORTS MAIN EVENT 8K UHD` at 100.
- No provisional broadcasts in the observed window; no stream URLs or credentials appeared in API responses or API logs.
- `LiveProviderValidationTests`: 2 passed with Xtream credentials set.

Notes from the run:
- Xtream EPG comes from the short-EPG endpoint, so broadcasts are only discovered roughly 24 hours ahead; fixtures further out legitimately have no broadcasts.
- The Xtream leg is validated; an M3U + XMLTV provider has not been validated live yet.

## Live validation (2026-12-04)

- Root cause of missing streams: the Xtream short-EPG endpoint returned HTTP 429 after roughly 70 requests. A sync queried 3,422 sports-like channels and only 69 returned listings; the UK Main Event channels were throttled while the VIP channel, early in the list, succeeded.
- Fix: use the provider's XMLTV guide in one request. The live guide is ~252 MB uncompressed and downloads in ~22s; the app's compressed request completed in ~8s. Parsing filters to the sports channels' EPG ids.
- Result: 1,264 broadcasts for the 8-day background window and 149 for today. Sheffield United v West Ham now lists 34 streams, including `VIP ★ SKY SPORTS MAIN EVENT 8K UHD`, `UK ★ SKY SPORTS MAIN EVENT FHD` and `UK ★ SKY SPORTS MAIN EVENT SD`.
- The XMLTV parser now accepts a `DOCTYPE` and no longer skips the programme immediately after a filtered-out one.
- Home dashboard verified live: 8 favourite channels with now/next, category shortcut opened Live TV pre-filtered, and a followed Sheffield United showed Millwall away on Tue 8 Dec.

## Fixes (2026-12-27)

- Date-only fixtures: TheSportsDB events with a `00:00:00` time (darts, golf) now set `ExternalFixture.HasExactStartTime = false`, persisted on `Fixture` (`AddFixtureExactStartTime` migration). The API exposes `hasExactStartTime`; the UI shows TBC / earliest guide time instead of `00:00` and displays each matched broadcast's start time.
- Darts matching: `SportsBroadcastMatcher` accepts same-day EPG programmes for date-only fixtures, adds darts keywords, token-overlap matching for abbreviated event names (ignoring format words like Round/Day), and token matching for competitions such as `PDC Darts` against `PDC World Darts Championship`. Darts fixtures now match Sky Sports F1/EPG sessions that are on the same UTC day.
- Sports layout: page is capped at 1280px and team matchups flow inline (`Home v Away`) instead of stretching across the full row on wide screens.
- Filters: selected sports, competitions, team, language and quality persist in `localStorage` (`signal.sportsSports`, `signal.sportsCompetitions`, `signal.sportsTeam`, `signal.sportsLanguage`, `signal.sportsQuality`) across navigation and reloads while still respecting explicit Home/dashboard team or sport links.
- TheSportsDB rate limits: requests are ordered today first, sports before extra soccer leagues, then other days; default sport priority starts with Golf then Darts. Requests are spaced evenly (`60s / TheSportsDbRequestsPerMinute`) instead of bursting. On a 429 the whole sync waits out the `Retry-After` cooldown and retries the same request, up to `TheSportsDbMaxRateLimitPauses` (default 3) per sync; after that it keeps partial results and skips remaining requests, leaving a cooldown that makes subsequent calls return quickly. API keys are redacted from warning logs.
- Background sync runs a today-only sync first and persists it before the full window sync, so today's darts/golf fixtures and matches are visible promptly even while the rest of the window is still rate-limited/paced.
- Observed TheSportsDB public key `123` throttling: intermittently allows a single request then returns Cloudflare `1015` with `Retry-After` 38-120s. The pause/retry logic still fetched and persisted today's darts fixture; full-window supplemental sync may complete gradually as throttling eases. Configuring a private `Sports__TheSportsDbApiKey` is advisable for reliable full-window syncs.
- Data note: TheSportsDB has no golf events listed for 24-28 Dec 2026 (off-week), so Golf can legitimately be empty on those days; darts events are present.
- Darts session times: TheSportsDB darts events use `strTime: 00:00:00`, but their `strResult` field carries session labels (e.g. `Afternoon Session (1230 GMT)`, `Evening Session (1900 GMT)`) and match order. `TheSportsDbApi` parses every session (`SessionTimePattern.Matches`, named regex groups) into `ExternalFixture.Sessions` — the earliest session start goes into `ScheduledAtUtc` while `HasExactStartTime = false` keeps same-day/evening EPG matching. Providers only state session starts, so each session's `EndUtc` is inferred from the next session's start; the final session's end is null. Sessions are persisted as JSON on `Fixture.SessionsJson` (`AddFixtureSessions` migration), exposed as `FixtureSummary.Sessions`, and the UI lists all sessions under the event name (e.g. `Afternoon Session 12:30–19:00 · Evening Session 19:00`) when a fixture has more than one. Fixtures without a session time fall back to earliest guide broadcast (`Guide time`) or `TBC`. Per-match staggered times like Flashscore's are not in TheSportsDB and would require another provider.
- Sync button regression (2026-12-30): `abb487b` gated the sports "Sync fixtures" button behind `isAdmin`, but a private local installation (`Authentication__Enabled=false`, the docker-compose default) has no sign-in, so nobody was ever an admin and the button disappeared. `App.tsx` now sets `isAdmin = true` when the installation reports authentication is disabled. The home dashboard's "Sync channels" button was never gated and kept working throughout.

## Remaining ideas
- Persist XMLTV programmes instead of fetching EPG during sync.
- Expose provider/sports configuration in Settings rather than environment variables.
- Live score polling more frequently than the fixture sync interval.
- Existing date-only fixtures keep `HasExactStartTime = true` after migration until the next fixture sync refreshes them.
