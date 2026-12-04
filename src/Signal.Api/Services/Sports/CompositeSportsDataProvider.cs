using Signal.Api.Models.Sports;

namespace Signal.Api.Services.Sports;

/// <summary>
/// Combines the primary football provider with TheSportsDB. Primary fixtures are
/// always kept and supplementary fixtures are only added when the primary source
/// does not already describe the same match or event.
/// </summary>
public sealed class CompositeSportsDataProvider(
    FootballDataApi primary,
    TheSportsDbApi supplement,
    ILogger<CompositeSportsDataProvider> logger) : ISportsDataProvider
{
    public bool IsConfigured => primary.IsConfigured || supplement.IsConfigured;

    public async Task<SportsDataSnapshot> GetSnapshotAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var primarySnapshot = primary.IsConfigured
            ? await primary.GetSnapshotAsync(fromUtc, toUtc, cancellationToken)
            : SportsDataSnapshot.Empty;

        var supplementSnapshot = SportsDataSnapshot.Empty;
        if (supplement.IsConfigured)
        {
            try
            {
                supplementSnapshot = await supplement.GetSnapshotAsync(fromUtc, toUtc, cancellationToken);
            }
            catch (SportsProviderException exception)
            {
                // The primary source remains usable even when the optional
                // supplement is rate-limited or unavailable.
                logger.LogWarning(exception, "TheSportsDB supplement could not be loaded; continuing with primary fixtures only.");
            }
        }

        return Merge(primarySnapshot, supplementSnapshot);
    }

    public static SportsDataSnapshot Merge(SportsDataSnapshot primary, SportsDataSnapshot supplement)
    {
        var competitions = primary.Competitions.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);
        var teams = primary.Teams.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);
        var fixtures = primary.Fixtures.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);

        var primaryCompetitions = primary.Competitions.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);
        var primaryTeams = primary.Teams.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);
        var seen = primary.Fixtures
            .Select(fixture => FixtureKey(fixture, primaryCompetitions, primaryTeams))
            .ToHashSet(StringComparer.Ordinal);

        var supplementCompetitions = supplement.Competitions.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);
        var supplementTeams = supplement.Teams.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);

        foreach (var fixture in supplement.Fixtures)
        {
            var key = FixtureKey(fixture, supplementCompetitions, supplementTeams);
            if (!seen.Add(key)) continue;
            if (fixtures.ContainsKey(fixture.ExternalId)) continue;

            if (!supplementCompetitions.TryGetValue(fixture.CompetitionExternalId, out var competition)) continue;
            if (fixture.HomeTeamExternalId is not null && !supplementTeams.ContainsKey(fixture.HomeTeamExternalId)) continue;
            if (fixture.AwayTeamExternalId is not null && !supplementTeams.ContainsKey(fixture.AwayTeamExternalId)) continue;

            fixtures[fixture.ExternalId] = fixture;
            competitions.TryAdd(competition.ExternalId, competition);
            if (fixture.HomeTeamExternalId is { } homeId && supplementTeams.TryGetValue(homeId, out var home))
                teams.TryAdd(homeId, home);
            if (fixture.AwayTeamExternalId is { } awayId && supplementTeams.TryGetValue(awayId, out var away))
                teams.TryAdd(awayId, away);
        }

        return new SportsDataSnapshot(competitions.Values.ToArray(), teams.Values.ToArray(), fixtures.Values.ToArray());
    }

    private static string FixtureKey(
        ExternalFixture fixture,
        IReadOnlyDictionary<string, ExternalCompetition> competitions,
        IReadOnlyDictionary<string, ExternalTeam> teams)
    {
        if (fixture.HomeTeamExternalId is { } homeId && fixture.AwayTeamExternalId is { } awayId &&
            teams.TryGetValue(homeId, out var home) && teams.TryGetValue(awayId, out var away))
        {
            return $"teams|{fixture.ScheduledAtUtc:yyyy-MM-dd}|{TeamNameMatcher.Normalize(home.Name)}|{TeamNameMatcher.Normalize(away.Name)}";
        }

        var competitionName = competitions.TryGetValue(fixture.CompetitionExternalId, out var competition)
            ? competition.Name
            : "";
        return $"event|{fixture.ScheduledAtUtc:yyyy-MM-dd}|{TeamNameMatcher.Normalize(competitionName)}|{TeamNameMatcher.Normalize(fixture.Name)}";
    }
}
