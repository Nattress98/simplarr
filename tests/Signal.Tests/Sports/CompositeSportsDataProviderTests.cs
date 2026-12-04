using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class CompositeSportsDataProviderTests
{
    [Fact]
    public void KeepsPrimaryFixturesAndSkipsSupplementaryDuplicates()
    {
        var primary = new SportsDataSnapshot(
            [new ExternalCompetition("fd:2021", "Premier League", "PL", "England", "Europe", null)],
            [
                new ExternalTeam("fd:64", "Liverpool FC", "Liverpool", null, "England"),
                new ExternalTeam("fd:66", "Manchester United FC", "Man United", null, "England")
            ],
            [
                new ExternalFixture(
                    "fd:419321", "fd:2021", "fd:64", "fd:66",
                    new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc),
                    "Scheduled", null, null)
            ]);

        var supplement = new SportsDataSnapshot(
            [
                new ExternalCompetition("tsdb:league:4328", "Premier League", null, "England", "Europe", null),
                new ExternalCompetition("tsdb:league:4482", "FA Cup", null, "England", "Europe", null)
            ],
            [
                new ExternalTeam("tsdb:team:64", "Liverpool", null, null, "England"),
                new ExternalTeam("tsdb:team:66", "Manchester United", null, null, "England"),
                new ExternalTeam("tsdb:team:133633", "Reading", null, null, "England"),
                new ExternalTeam("tsdb:team:134258", "Stockport County", null, null, "England")
            ],
            [
                new ExternalFixture(
                    "tsdb:event:duplicate", "tsdb:league:4328", "tsdb:team:64", "tsdb:team:66",
                    new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc),
                    "Scheduled", null, null),
                new ExternalFixture(
                    "tsdb:event:facup", "tsdb:league:4482", "tsdb:team:133633", "tsdb:team:134258",
                    new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc),
                    "Scheduled", null, null)
            ]);

        var merged = CompositeSportsDataProvider.Merge(primary, supplement);

        Assert.Equal(2, merged.Fixtures.Count);
        Assert.Contains(merged.Fixtures, item => item.ExternalId == "fd:419321");
        Assert.Contains(merged.Fixtures, item => item.ExternalId == "tsdb:event:facup");
        Assert.DoesNotContain(merged.Fixtures, item => item.ExternalId == "tsdb:event:duplicate");

        Assert.Equal(2, merged.Competitions.Count);
        Assert.Contains(merged.Competitions, item => item.ExternalId == "fd:2021");
        Assert.Contains(merged.Competitions, item => item.ExternalId == "tsdb:league:4482");
        Assert.DoesNotContain(merged.Competitions, item => item.ExternalId == "tsdb:league:4328");

        // Teams only travel with the fixtures that were actually kept.
        Assert.Equal(4, merged.Teams.Count);
        Assert.DoesNotContain(merged.Teams, item => item.ExternalId == "tsdb:team:64");
        Assert.Contains(merged.Teams, item => item.ExternalId == "tsdb:team:133633");
    }

    [Fact]
    public void SkipsSupplementaryEventsThatMatchAPrimaryEvent()
    {
        var kickoff = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var primary = new SportsDataSnapshot(
            [new ExternalCompetition("fd:golf", "European Tour", null, "International", "International", null, "Golf")],
            [],
            [
                new ExternalFixture(
                    "fd:golf:round2", "fd:golf", null, null, kickoff,
                    "Scheduled", null, null, "Australian Open Round 2", "Kingston Heath Golf Club")
            ]);

        var supplement = new SportsDataSnapshot(
            [new ExternalCompetition("tsdb:league:4426", "European Tour", null, "International", "International", null, "Golf")],
            [],
            [
                new ExternalFixture(
                    "tsdb:event:round2", "tsdb:league:4426", null, null, kickoff,
                    "Scheduled", null, null, "Australian Open Round 2", "Kingston Heath Golf Club"),
                new ExternalFixture(
                    "tsdb:event:round3", "tsdb:league:4426", null, null, kickoff.AddDays(1),
                    "Scheduled", null, null, "Australian Open Round 3", "Kingston Heath Golf Club")
            ]);

        var merged = CompositeSportsDataProvider.Merge(primary, supplement);

        Assert.Equal(2, merged.Fixtures.Count);
        Assert.Contains(merged.Fixtures, item => item.ExternalId == "fd:golf:round2");
        Assert.Contains(merged.Fixtures, item => item.ExternalId == "tsdb:event:round3");
        Assert.DoesNotContain(merged.Fixtures, item => item.ExternalId == "tsdb:event:round2");
    }

    [Fact]
    public void ReturnsPrimarySnapshotWhenTheSupplementIsEmpty()
    {
        var primary = new SportsDataSnapshot(
            [new ExternalCompetition("fd:2021", "Premier League", "PL", "England", "Europe", null)],
            [new ExternalTeam("fd:64", "Liverpool FC", null, null, "England")],
            [
                new ExternalFixture(
                    "fd:1", "fd:2021", "fd:64", null,
                    new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc),
                    "Scheduled", null, null)
            ]);

        var merged = CompositeSportsDataProvider.Merge(primary, SportsDataSnapshot.Empty);

        Assert.Single(merged.Competitions);
        Assert.Single(merged.Teams);
        Assert.Single(merged.Fixtures);
    }
}
