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

## Remaining ideas
- Persist XMLTV programmes instead of fetching EPG during sync.
- Expose provider/sports configuration in Settings rather than environment variables.
- Live score polling more frequently than the fixture sync interval.
