using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models.Sports;

namespace Signal.Api.Services.Sports;

/// <summary>Result of a fixture synchronisation run.</summary>
public sealed record SportsSyncResult(
    bool ProviderConfigured,
    int CompetitionCount,
    int TeamCount,
    int FixtureCount,
    int BroadcastCount,
    DateTime SyncedAtUtc);

/// <summary>
/// Synchronises fixtures from the configured external provider and rebuilds
/// broadcast associations from provider EPG data. The operation is idempotent:
/// competitions, teams and fixtures are upserted by external identifier and
/// broadcasts are replaced for the synchronised window.
/// </summary>
public sealed class SportsSyncService(
    SignalDbContext db,
    ISportsDataProvider provider,
    IProviderEpgCatalog epgCatalog,
    SportsBroadcastMatcher matcher,
    IOptions<SportsOptions> options,
    ILogger<SportsSyncService> logger)
{
    // The background service and the manual endpoint share the same database, so
    // overlapping runs could replace each other's broadcasts. Serialise them.
    private static readonly SemaphoreSlim SyncGate = new(1, 1);

    public async Task<SportsSyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var from = DateTime.UtcNow.Date.AddDays(-settings.DaysBehind);
        var to = DateTime.UtcNow.Date.AddDays(settings.DaysAhead + 1);
        return await SyncAsync(from, to, cancellationToken);
    }

    public async Task<SportsSyncResult> SyncAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        await SyncGate.WaitAsync(cancellationToken);
        try
        {
            return await SyncCoreAsync(fromUtc, toUtc, cancellationToken);
        }
        finally
        {
            SyncGate.Release();
        }
    }

    private async Task<SportsSyncResult> SyncCoreAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (!provider.IsConfigured)
        {
            logger.LogInformation("Sports sync skipped because no football data provider is configured.");
            return new SportsSyncResult(false, 0, 0, 0, 0, now);
        }

        var snapshot = await provider.GetSnapshotAsync(fromUtc, toUtc, cancellationToken);

        var competitions = await db.Competitions.ToDictionaryAsync(item => item.ExternalId, StringComparer.Ordinal, cancellationToken);
        foreach (var item in snapshot.Competitions)
        {
            if (!competitions.TryGetValue(item.ExternalId, out var competition))
            {
                competition = new Competition { ExternalId = item.ExternalId, CreatedAtUtc = now };
                db.Competitions.Add(competition);
                competitions[item.ExternalId] = competition;
            }
            competition.Name = item.Name;
            competition.Code = item.Code;
            competition.Country = item.Country;
            competition.Region = item.Region;
            competition.LogoUrl = item.LogoUrl;
            competition.Sport = item.Sport;
        }

        var teams = await db.Teams.ToDictionaryAsync(item => item.ExternalId, StringComparer.Ordinal, cancellationToken);
        foreach (var item in snapshot.Teams)
        {
            if (!teams.TryGetValue(item.ExternalId, out var team))
            {
                team = new Team { ExternalId = item.ExternalId, CreatedAtUtc = now };
                db.Teams.Add(team);
                teams[item.ExternalId] = team;
            }
            team.Name = item.Name;
            team.ShortName = item.ShortName;
            team.LogoUrl = item.LogoUrl;
            team.Country = item.Country;
        }

        await db.SaveChangesAsync(cancellationToken);

        var fixtures = await db.Fixtures.ToDictionaryAsync(item => item.ExternalId, StringComparer.Ordinal, cancellationToken);
        foreach (var item in snapshot.Fixtures)
        {
            if (!competitions.TryGetValue(item.CompetitionExternalId, out var competition))
                continue;

            Team? home = null;
            if (item.HomeTeamExternalId is not null)
            {
                if (!teams.TryGetValue(item.HomeTeamExternalId, out home)) continue;
            }

            Team? away = null;
            if (item.AwayTeamExternalId is not null)
            {
                if (!teams.TryGetValue(item.AwayTeamExternalId, out away)) continue;
            }

            if (!fixtures.TryGetValue(item.ExternalId, out var fixture))
            {
                fixture = new Fixture { ExternalId = item.ExternalId };
                db.Fixtures.Add(fixture);
                fixtures[item.ExternalId] = fixture;
            }

            fixture.CompetitionId = competition.Id;
            fixture.HomeTeamId = home?.Id;
            fixture.AwayTeamId = away?.Id;
            fixture.Name = item.Name;
            fixture.Venue = item.Venue;
            fixture.ScheduledAtUtc = item.ScheduledAtUtc;
            fixture.HasExactStartTime = item.HasExactStartTime;
            fixture.SessionsJson = item.Sessions is { Count: > 0 } sessions
                ? JsonSerializer.Serialize(sessions)
                : null;
            fixture.Status = item.Status;
            fixture.HomeScore = item.HomeScore;
            fixture.AwayScore = item.AwayScore;
            fixture.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);

        var windowFixtures = await db.Fixtures
            .Include(fixture => fixture.Competition)
            .Include(fixture => fixture.HomeTeam)
            .Include(fixture => fixture.AwayTeam)
            .Where(fixture => fixture.ScheduledAtUtc >= fromUtc && fixture.ScheduledAtUtc < toUtc)
            .ToListAsync(cancellationToken);

        var programmes = await epgCatalog.GetSportsProgrammesAsync(fromUtc, toUtc, cancellationToken);
        var broadcastCount = await ReplaceBroadcastsAsync(windowFixtures, programmes, now, cancellationToken);

        logger.LogInformation(
            "Sports sync completed: {Competitions} competitions, {Teams} teams, {Fixtures} fixtures, {Broadcasts} broadcasts.",
            snapshot.Competitions.Count, snapshot.Teams.Count, snapshot.Fixtures.Count, broadcastCount);

        return new SportsSyncResult(
            true,
            snapshot.Competitions.Count,
            snapshot.Teams.Count,
            snapshot.Fixtures.Count,
            broadcastCount,
            now);
    }

    private async Task<int> ReplaceBroadcastsAsync(
        IReadOnlyList<Fixture> fixtures,
        IReadOnlyList<ChannelProgramme> programmes,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (fixtures.Count == 0) return 0;

        var fixtureIds = fixtures.Select(fixture => fixture.Id).ToArray();
        var existing = await db.Broadcasts
            .Where(broadcast => fixtureIds.Contains(broadcast.FixtureId))
            .ToListAsync(cancellationToken);
        if (existing.Count > 0) db.Broadcasts.RemoveRange(existing);

        var added = 0;
        foreach (var fixture in fixtures)
        {
            if (fixture.Competition is null) continue;

            var matches = matcher.Match(fixture, fixture.Competition, fixture.HomeTeam, fixture.AwayTeam, programmes);
            foreach (var match in matches)
            {
                db.Broadcasts.Add(new Broadcast
                {
                    FixtureId = fixture.Id,
                    ChannelId = match.Channel.Id,
                    ProgrammeTitle = match.Programme.Title,
                    StartUtc = match.Programme.StartUtc.UtcDateTime,
                    EndUtc = match.Programme.StopUtc.UtcDateTime,
                    MatchConfidence = match.Confidence,
                    CreatedAtUtc = now
                });
                added++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return added;
    }
}
