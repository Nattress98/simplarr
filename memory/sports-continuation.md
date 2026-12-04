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
- `ProviderEpgCatalog` reads sports-like channels, then loads M3U XMLTV or Xtream short EPG.
- `SportsBroadcastMatcher` scores home (30), away (30), timing (20), competition (10), context (10).
- Broadcasts at or above `ProvisionalMatchThreshold` (75) are stored; `IsProvisional` is true below `AutoMatchThreshold` (90).
- Team name normalisation handles accents, `FC`/`AFC`/club suffixes and `Utd` → `United`.

### Sync
- `SportsSyncService` upserts competitions/teams/fixtures and replaces broadcasts for the window.
- `SportsSyncBackgroundService` runs every `SyncIntervalHours`, creating a DI scope per run.
- Sync runs are serialised, so the background service and the manual endpoint cannot replace each other's broadcasts.
- `POST /api/v1/sports/sync` triggers a manual sync; `{ "date": "YYYY-MM-DD" }` fetches just that UTC day, `{ fromUtc, toUtc }` fetches a range, and an empty body uses the configured window.

### Broadcast coverage
- Xtream EPG lookups cover every sports-like channel on the provider by default, with `Sports:EpgRequestConcurrency` parallel requests (default 8). Set `Sports:MaxEpgChannels` to a positive value to cap requests on slow providers.
- Every matching channel is stored and returned; the schedule lists all of them, best confidence and quality first.
- The Xtream short-EPG endpoint only exposes a short forward window, so distant fixtures legitimately have no programmes yet.

### API
- `GET /api/v1/sports/competitions[/{id}]`
- `GET /api/v1/sports/teams[/{id}]`, `GET /api/v1/sports/teams/{id}/fixtures`
- `GET /api/v1/sports/fixtures`, `/fixtures/live`, `/fixtures/{id}`
- `GET /api/v1/sports/fixtures/{id}/broadcasts`
- `GET /api/v1/sports/search?q=...`
- Fixture filters: `date` (single UTC day, defaults to today), `competitionId`, `teamId`, `team`, `status`, `live`, `from`, `to`, `language`, `quality`.

### Frontend
- `apps/web/src/sports.tsx` is a day-by-day schedule: prev/next day steps, a Today shortcut, a date picker, and per-day sync.
- Fixtures are grouped by competition with kickoff time, team badges, score/status and inline channel buttons for every matched stream.
- Filters: competition, team search, status, language, quality.
- Broadcast buttons open the existing player through `App.tsx`; provisional matches use a dashed chip.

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

## Remaining ideas
- Team favourites and followed-competition preferences.
- Persist XMLTV programmes instead of fetching EPG during sync.
- Expose provider/sports configuration in Settings rather than environment variables.
- Live score polling more frequently than the fixture sync interval.
