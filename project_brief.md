# SIGNAL — Product & Engineering Specification

**Document type:** Agent handoff / implementation specification  
**Status:** Approved architecture baseline  
**Product:** Signal IPTV  
**Initial release:** Web / PWA MVP  
**Future platforms:** Android TV, Google TV, iOS, Apple TV

---

# 1. Product overview

Signal is a modern, self-hostable IPTV platform focused on making live television easier to browse, discover and watch.

Its main differentiator is sports discovery.

Instead of requiring users to browse hundreds or thousands of IPTV channels, Signal should allow users to find a football fixture and see every available broadcast across their imported IPTV providers.

Users can filter available broadcasts by language, quality and other channel metadata, then play their selected stream directly.

Signal must support two deployment models:

**Self-hosted**
- Entire application runs on the user's infrastructure.
- No dependency on Signal's hosted infrastructure.
- Authentication is optional.
- Multiple user accounts are supported.
- Local database and configuration.
- Remote access supported through standard reverse proxies.
- No mandatory registration, subscriptions or licensing.
- Behaves like a native app, with transition animations and apple ux.

**Hosted**
- Signal provides a centrally managed API.
- Multiple users and installations are supported.
- Authentication is mandatory.
- Shared sports fixture data and caching.
- Managed database and infrastructure.

Both deployment models must use the same backend codebase and API contract.

## Core principles

1. API-first architecture. The API is the product; the web app is its first client.
2. Future native applications must consume the same API.
3. Never proxy, relay, transcode or otherwise handle video streams.
4. Self-hosted installations must work independently of Signal's infrastructure.
5. Authentication must be locally hosted and free.
6. External sports data providers must be interchangeable.
7. Keep the implementation simple. Avoid unnecessary abstractions, dependencies and projects.
8. Use TDD and deliver working functionality incrementally.

# 2. Technology stack

Use these technologies unless there is a compelling technical reason to change them.

| Area | Technology |
|---|---|
| Backend | ASP.NET Core 10 |
| Language | C# |
| API | REST + OpenAPI |
| Frontend | React + TypeScript |
| Frontend build | Vite |
| Styling | Tailwind CSS |
| UI components | Radix UI where useful |
| Routing | React Router |
| API state | TanStack Query |
| Database | SQLite / PostgreSQL |
| ORM | Entity Framework Core |
| Authentication | ASP.NET Core Identity |
| Video | HTML5 + hls.js |
| Backend tests | xUnit |
| Frontend tests | Vitest |
| E2E tests | Playwright |
| Deployment | Docker |
| API client generation | OpenAPI-generated TypeScript client Scalar |

Avoid adding libraries for functionality that can be implemented cleanly using the existing stack.

# 3. Repository structure

Use a monorepo.

Keep the .NET backend deliberately simple: ONE application project.

Do not split the API into Domain, Application, Infrastructure, Contracts or other class libraries.

Use folders and namespaces to maintain separation.

Recommended structure:

```text
signal/
│
├── src/
│   └── Signal.Api/
│       ├── Endpoints/
│       ├── Data/
│       │   ├── Entities/
│       │   ├── Configurations/
│       │   └── Migrations/
│       ├── Services/
│       │   ├── Providers/
│       │   ├── Epg/
│       │   ├── Sports/
│       │   ├── Playback/
│       │   └── Authentication/
│       ├── Models/
│       ├── Background/
│       ├── Middleware/
│       ├── Configuration/
│       ├── wwwroot/
│       ├── Program.cs
│       └── Signal.Api.csproj
│
├── apps/
│   └── web/
│       ├── src/
│       │   ├── app/
│       │   ├── components/
│       │   ├── features/
│       │   │   ├── auth/
│       │   │   ├── sports/
│       │   │   ├── live-tv/
│       │   │   ├── epg/
│       │   │   ├── providers/
│       │   │   └── settings/
│       │   ├── hooks/
│       │   ├── services/
│       │   └── styles/
│       └── package.json
│
├── tests/
│   └── Signal.Tests/
│       ├── Unit/
│       ├── Integration/
│       ├── Providers/
│       └── Architecture/
│
├── deploy/
│   ├── Dockerfile
│   ├── docker-compose.yml
│   └── docker-compose.dev.yml
│
├── docs/
│   ├── architecture.md
│   ├── api.md
│   └── development.md
│
├── AGENTS.md
├── README.md
└── .gitignore
```

The backend should use straightforward dependency injection and service classes.

Minimal APIs are preferred for HTTP endpoints.

Do not introduce CQRS frameworks, MediatR, event buses or repository abstractions without a demonstrated need.

EF Core DbContext is sufficient for most database operations.

# 4. Architecture

The application is a modular monolith.

```text
                 CLIENT APPLICATIONS
            ┌──────────┬───────────┐
            │ React    │ Native TV │
            │ PWA      │ Future    │
            └────┬─────┴─────┬─────┘
                 │           │
                 ▼           ▼
              SIGNAL REST API
                 │
       ┌─────────┼─────────────┐
       │         │             │
    Identity  IPTV/EPG      Sports
       │         │             │
       └─────────┼─────────────┘
                 │
             EF Core
                 │
           SQLite / PostgreSQL
                 │
         Background Services

Client ───────────────────► IPTV Provider
             Direct video playback
```

The API is responsible for:

- User authentication and permissions.
- Provider configuration.
- Playlist ingestion.
- Channel catalogue.
- Channel metadata enrichment.
- EPG ingestion and mapping.
- Sports fixtures and matching.
- Broadcast discovery.
- Playback URL resolution.
- Favourites and preferences.
- Background synchronisation.

The frontend must not independently parse playlists or implement business logic that belongs in the backend.

# 5. Database

Use EF Core.

Self-hosted:
- SQLite.

Hosted:
- PostgreSQL.

Keep the schema compatible with both database engines.

Do not introduce Redis or other infrastructure for MVP.

Core entities:

**Installation**
- Id
- Name
- AuthenticationEnabled
- CreatedAt

**ApplicationUser**
- ASP.NET Core Identity user.
- InstallationId where applicable.

**Provider**
- Id
- Name
- Type (M3U / Xtream)
- Enabled
- LastSyncAt

**ProviderCredential**
- ProviderId
- EncryptedCredentials

**Channel**
- Id
- ProviderId
- ExternalId
- OriginalName
- DisplayName
- LogoUrl
- Category
- Language
- Region
- Quality
- EpgChannelId

**EpgProgramme**
- Id
- EpgChannelId
- Title
- Description
- Category
- StartUtc
- EndUtc

**EpgChannel**
- Id
- ProviderId
- ExternalId
- Name

**ChannelEpgMapping**
- ChannelId
- EpgChannelId
- IsManual

**Competition**
- Id
- ExternalId
- Name
- Country

**Team**
- Id
- ExternalId
- Name
- ShortName

**Fixture**
- Id
- CompetitionId
- HomeTeamId
- AwayTeamId
- StartUtc
- Status
- HomeScore
- AwayScore

**Broadcast**
- Id
- FixtureId
- ChannelId
- ProgrammeId
- MatchConfidence

**FixtureAlias**
- Id
- TeamId
- Alias

**UserFavourite**
- UserId
- EntityType
- EntityId

**UserPreference**
- UserId
- Key
- Value

Add indexes for:
- Provider and external channel ID.
- EPG channel ID.
- Programme start/end times.
- Fixture start time and competition.
- Team names and aliases.
- User favourites.

Do not store provider stream URLs redundantly in the Channel entity if they can be resolved through the provider adapter.

# 6. IPTV integration

Support two source types:

1. M3U / Extended M3U.
2. Xtream Codes API.

Implement separate adapters that translate provider data into a common internal channel model.

Avoid duplicating business logic between adapters.

## M3U metadata

Parse, where available:

- tvg-id
- tvg-name
- tvg-logo
- group-title
- tvg-chno
- tvg-language
- tvg-country
- catchup
- catchup-days
- Stream URL
- Original display name

Metadata fields are optional and provider conventions vary.

## Xtream metadata

Support:
- Authentication and server information.
- Live categories.
- Live streams.
- Stream IDs.
- Channel logos.
- EPG channel IDs.
- Category information.
- Stream format information.
- Provider-supplied XMLTV.

Do not implement VOD or series.

## Channel enrichment

Keep original channel metadata unchanged.

Create parsed/enriched fields separately.

Extract:
- Language: EN, FR, DE, ES, IT, etc.
- Quality: SD, HD, FHD, UHD, 4K.
- Region: UK, US, CA, AU, etc.
- Normalised channel name.
- Original provider category.

Use confidence scores and allow manual corrections.

Do not mistake region identifiers for language identifiers.

## Provider sync

Imports must be idempotent.

- Upsert existing channels.
- Preserve favourites.
- Preserve manual EPG mappings.
- Mark missing channels unavailable.
- Record errors.
- Support retrying failed imports.
- Do not delete and recreate the entire catalogue on every sync.

# 7. EPG

MVP EPG source: provider-supplied EPG only.

Support:
- Xtream XMLTV endpoint.
- M3U url-tvg / x-tvg-url metadata.
- XMLTV parsing.

Parse:
- Channel identifiers.
- Display names.
- Programme titles.
- Descriptions.
- Categories.
- Start and end times.
- Language metadata.
- Programme icons where available.

Use a streaming XML parser to handle large XMLTV files efficiently.

Store all programme times in UTC.

Support timezone offsets and daylight saving transitions correctly.

## Channel matching

Match channels using:

1. Exact EPG identifier.
2. Exact normalised channel name.
3. Fuzzy name matching.
4. Manual user mapping.

Manual mappings must survive provider refreshes.

Do not build custom EPG URL management into MVP.

# 8. Sports discovery

Football only for MVP.

Sports discovery combines:
- External football fixture API.
- Provider EPG data.

The external API provides:
- Teams.
- Competitions.
- Fixtures.
- Kick-off times.
- Fixture status.
- Scores, where available.

The EPG provides:
- Broadcast evidence.
- Channel association.
- Programme timings.
- Programme descriptions.

The external API must not be treated as a source of IPTV stream availability.

## External provider strategy

Investigate:
- football-data.org.
- TheSportsDB.

Prefer free plans.

Check commercial licensing, attribution and redistribution restrictions before using a provider in hosted production.

Create a small interchangeable provider interface.

Do not introduce a complex plugin system.

Store fixture data locally and cache responses to minimise API usage.

Self-hosters should be able to supply their own API credentials.

If no external sports provider is configured, retain basic EPG-derived sports discovery.

## Event matching

Implement a matching service that:

1. Identifies likely football programmes.
2. Extracts team names.
3. Normalises team names and aliases.
4. Compares fixture timings.
5. Identifies competition names where possible.
6. Associates EPG programmes with fixtures.
7. Groups matching channels into broadcasts.

Initial confidence scoring:

| Criterion | Weight |
|---|---:|
| Home team | 30 |
| Away team | 30 |
| Timing | 20 |
| Competition | 10 |
| Football context | 10 |

Suggested handling:
- 90–100: Automatic association.
- 75–89: Provisional association.
- Below 75: No automatic association.

These thresholds must be configurable and tested.

Avoid false-positive matches.

## Broadcast model

One fixture can have multiple broadcasts.

One broadcast can have multiple stream options through different channels/providers.

Example:

```text
Fixture:
  Manchester United vs Chelsea

Broadcasts:
  Sky Sports Main Event EN
  Sky Sports Premier League EN
  beIN Sports 1 FR
  DAZN 1 ES

Each channel resolves to its own provider stream.
```

Users must be able to filter available broadcasts by language and quality.

# 9. Playback

ABSOLUTE REQUIREMENT: Signal must never proxy, relay or transcode video streams.

The client connects directly to the IPTV provider.

The API may resolve a playback URL and return it to the client.

Playback flow:

1. User selects channel.
2. Client calls playback resolution endpoint.
3. Backend resolves the provider stream URL.
4. Backend returns URL and playback metadata.
5. Client connects directly to the IPTV provider.
6. Video plays in the browser.

Support:
- HLS using hls.js.
- Native HTML5 playback where supported.
- MPEG-TS compatibility testing.
- Appropriate playback error messages.
- Stream switching.
- Full-screen mode.

Do not assume every provider stream is browser compatible.

Known limitations:
- CORS.
- HTTPS/HTTP mixed content.
- Unsupported codecs.
- Provider request-header restrictions.
- Browser format limitations.

Do not solve these by introducing a proxy.

Never expose provider passwords or unnecessary credentials in playback responses.

Do not persist resolved URLs in local storage.

# 10. Authentication

Use ASP.NET Core Identity.

Do not depend on external authentication providers.

Self-hosted:
- Authentication configurable.
- Multiple user accounts supported.
- Anonymous single-user mode available.
- Local registration configurable.
- Local administrator account.

Hosted:
- Authentication mandatory.
- Multi-user support.
- Per-user data isolation.

Implement:
- Password hashing.
- Access tokens.
- Refresh tokens with rotation.
- Token revocation.
- Rate limiting.
- Role-based authorisation.
- Administrator permissions.

Do not invent fake anonymous accounts.

When authentication is disabled, use an explicit shared-workspace model. Do not accidentally expose individual users' data.

Protect provider credentials using encryption at rest.

Never log passwords, API keys, refresh tokens or full credential-bearing playlist URLs.

Self-hosted installations must not require Signal's hosted service to authenticate users.

# 11. API

Version all endpoints:

`/api/v1/`

Use REST conventions, DTOs and OpenAPI.

## Installation

- GET `/installation`
- GET `/health`
- GET `/version`
- GET `/capabilities`

Installation configuration must be publicly readable before authentication.

## Authentication

- POST `/auth/login`
- POST `/auth/register`
- POST `/auth/refresh`
- POST `/auth/logout`
- GET `/auth/me`
- POST `/auth/change-password`

## Providers

- GET `/providers`
- POST `/providers`
- GET `/providers/{id}`
- PUT `/providers/{id}`
- DELETE `/providers/{id}`
- POST `/providers/{id}/test`
- POST `/providers/{id}/sync`

## Channels

- GET `/channels`
- GET `/channels/{id}`
- GET `/channels/{id}/playback`
- GET `/channels/{id}/epg`

Support filtering by:
- Search.
- Category.
- Provider.
- Language.
- Quality.
- Favourites.

## EPG

- GET `/epg/now`
- GET `/epg/next`
- GET `/epg/schedule`
- GET `/epg/search`
- GET `/epg/channels`

## Sports

- GET `/sports/fixtures`
- GET `/sports/fixtures/live`
- GET `/sports/fixtures/{id}`
- GET `/sports/fixtures/{id}/broadcasts`
- GET `/sports/competitions`
- GET `/sports/teams`
- GET `/sports/teams/{id}/fixtures`
- GET `/sports/search`

## Preferences

- GET `/preferences`
- PUT `/preferences`
- GET `/favourites`
- POST `/favourites`
- DELETE `/favourites/{id}`
- GET `/history`

Generate the TypeScript API client from OpenAPI.

The React application must consume the API rather than independently implementing backend business rules.

# 12. Frontend and design

The visual direction is approved.

Use a dark, modern streaming-service interface with a restrained red accent.

The design should feel contemporary, polished and purpose-built for live sports.

Avoid generic admin dashboard aesthetics.

## Navigation

Desktop:
- Home
- Sports
- Live TV
- Guide
- Favourites
- Settings

Mobile:
- Home
- Sports
- Live TV
- Guide
- Profile

## Sports page

This is the primary differentiating feature.

Display:
- Live matches.
- Upcoming fixtures.
- Competition filters.
- Team search.
- Favourite teams.
- Match cards.
- Broadcast availability.

Selecting a match should show available broadcasts grouped by channel and language.

Users can set a preferred language globally and override it per match.

## Live TV

Display:
- Channel categories.
- Search.
- Favourites.
- Provider information where useful.
- Language filters.
- Quality filters.
- Channel logos.

## Guide

Display:
- Current programmes.
- Upcoming programmes.
- Programme descriptions.
- Channel schedule.
- Quick channel playback.

## Player

Display:
- Full-screen video.
- Channel information.
- Current/next programme.
- Language and quality.
- Stream switching.
- Keyboard and touch controls.

Keep the player persistent across navigation where practical.

## Native app readiness

Although native applications are deferred, support:
- Accessible focus states.
- Keyboard navigation.
- Predictable focus order.
- Large interactive elements.
- No hover-only functionality.
- Responsive layouts.

Do not build native applications during MVP.

# 13. Docker and deployment

Production must use one Docker image.

Use a multi-stage Dockerfile:

1. Node builds React.
2. .NET SDK publishes ASP.NET Core.
3. ASP.NET runtime image contains both.
4. ASP.NET Core serves React static files and API endpoints.

Production should not require Nginx or a separate frontend container.

Development can use separate frontend and backend containers for hot reload.

Self-hosted deployment:
- SQLite.
- Persistent `/data` volume.
- Configurable environment variables.
- Health checks.
- Restart policy.

Hosted deployment:
- PostgreSQL.
- Managed secrets.
- HTTPS.
- Centralised logging.
- Tenant isolation.

Support reverse proxies such as Caddy, Nginx and Traefik.

Remote access is supported through standard reverse-proxy configuration. Do not develop a proprietary remote-access tunnel.

# 14. Background processing

Use ASP.NET Core BackgroundService.

No external job scheduler is necessary for MVP.

Background jobs:

- Provider synchronisation.
- EPG import.
- Fixture synchronisation.
- Live score refresh.
- Sports matching.
- Expired programme cleanup.

Initial configurable schedules:
- Provider sync: 6–12 hours.
- EPG sync: 4–6 hours.
- Fixture sync: 6–12 hours.
- Live scores: 1–5 minutes where API quota permits.
- Cleanup: daily.

Implement:
- Idempotency.
- Cancellation.
- Retry handling.
- Error logging.
- Database-backed job status.

Avoid duplicate simultaneous jobs.

Ensure scheduling is coordinated in hosted multi-instance deployments.

# 15. Testing and quality

Use TDD.

Backend:
- xUnit.
- ASP.NET Core integration testing.
- EF Core SQLite integration database.

Frontend:
- Vitest.
- React Testing Library.

E2E:
- Playwright.

Test:
- M3U parsing.
- Xtream integration.
- XMLTV parsing.
- Timezone handling.
- Language extraction.
- Channel matching.
- Fixture matching.
- Provider sync.
- Authentication.
- Multi-user isolation.
- Playback resolution.
- API contracts.
- Mobile responsive behaviour.

Use realistic provider fixtures and anonymised sample data.

Never use real user IPTV credentials in tests or source control.

# 16. MVP milestones

Implement in this order.

**Milestone 1 — Foundation**
- Monorepo.
- Single ASP.NET Core project.
- React/Vite project.
- Docker development setup.
- SQLite.
- EF Core.
- OpenAPI.
- Installation configuration.
- Health endpoint.

**Milestone 2 — Authentication**
- ASP.NET Core Identity.
- Optional self-hosted authentication.
- Multi-user support.
- Admin role.
- Secure credential storage.

**Milestone 3 — IPTV providers**
- M3U import.
- Xtream import.
- Channel catalogue.
- Categories.
- Language extraction.
- Quality extraction.
- Provider synchronisation.

**Milestone 4 — EPG**
- XMLTV parser.
- Provider EPG discovery.
- Channel matching.
- Now/next.
- Programme schedule.

**Milestone 5 — Playback**
- Playback resolution.
- HLS support.
- HTML5 playback.
- Full-screen player.
- Channel switching.
- Error handling.

**Milestone 6 — Sports**
- Football fixture integration.
- Teams and competitions.
- Fixture synchronisation.
- EPG event extraction.
- Team alias matching.
- Broadcast matching.
- Language filtering.

**Milestone 7 — Frontend polish**
- Sports-first homepage.
- Live TV.
- Guide.
- Favourites.
- Responsive desktop/mobile layouts.
- PWA support.
- Accessibility.

**Milestone 8 — Release**
- Production Dockerfile.
- Compose configuration.
- Backup documentation.
- Security review.
- E2E tests.
- GHCR publishing.
- Self-hosting documentation.

# 17. Explicitly out of scope

Do not implement these during MVP:

- VOD.
- Series.
- Catch-up.
- Recording or DVR.
- Video proxying.
- Transcoding.
- Native TV applications.
- Jellyfin/Plex integration.
- Cross-device playback synchronisation.
- Paid subscriptions.
- Proprietary remote access.
- Multiple sports beyond football.
- Custom EPG source management.

Do not introduce speculative abstractions for these features.

# 18. Agent working instructions

These rules apply to all coding agents.

## General

- Read this specification and AGENTS.md before working.
- Inspect existing code before modifying it.
- Follow the established architecture.
- Keep changes focused.
- Prefer simple, readable solutions.
- Do not create extra projects without approval.
- Do not introduce unnecessary packages.
- Do not duplicate business logic.
- Do not leave TODOs for core functionality.
- Never silently change approved architectural decisions.

## Development workflow

1. Understand the task.
2. Identify affected components.
3. Write or update tests.
4. Implement the smallest complete solution.
5. Run relevant tests.
6. Run the build.
7. Review for unnecessary complexity.
8. Update documentation where appropriate.

Do not claim tests passed unless they were actually executed.

## Architecture constraints

- One backend application project.
- One frontend application.
- One test project initially.
- Modular monolith, not microservices.
- REST API is the source of truth.
- OpenAPI-generated frontend types.
- EF Core for persistence.
- SQLite and PostgreSQL compatibility.
- No video proxying under any circumstances.

## Agent collaboration

When multiple agents are used:

- Assign clear, non-overlapping responsibilities.
- Establish API contracts before parallel frontend/backend implementation.
- Avoid simultaneous modifications to shared files.
- Require tests before considering a task complete.
- Have one coordinating agent review integration.

Do not let agents independently invent alternative architectures.

# 19. Definition of done

The MVP is ready for release when a new user can:

1. Deploy Signal using Docker.
2. Configure the installation without contacting Signal's servers.
3. Enable or disable authentication.
4. Create multiple local accounts.
5. Import M3U and Xtream sources.
6. Browse and filter channels.
7. View provider-supplied EPG information.
8. Watch supported streams directly in the browser.
9. Browse football fixtures.
10. Find broadcasts associated with fixtures.
11. Filter broadcasts by language.
12. Save favourites.
13. Use the application on desktop and mobile.
14. Access a self-hosted instance remotely through a reverse proxy.

---

# 20. First agent assignment

Do not attempt to implement the entire specification immediately.

Start with **Milestone 1 — Foundation**.

The first task is to:

1. Initialise the repository.
2. Create the single ASP.NET Core application project.
3. Create the React/Vite application.
4. Configure EF Core and SQLite.
5. Configure OpenAPI.
6. Implement installation configuration and health endpoints.
7. Configure development Docker Compose with frontend/backend hot reload.
8. Create the production multi-stage Dockerfile.
9. Add the initial automated tests.
10. Write the project README and AGENTS.md.

At completion, demonstrate:

- The frontend starts successfully.
- The backend starts successfully.
- The frontend can call the backend.
- OpenAPI is accessible.
- SQLite persists between container restarts.
- The production Docker image builds and serves the application.

**Do not start Milestone 2 until Milestone 1 is complete, tested and reviewed.**