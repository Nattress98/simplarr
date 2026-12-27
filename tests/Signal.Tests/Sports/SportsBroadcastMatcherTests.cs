using Microsoft.Extensions.Options;
using Signal.Api.Models;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class SportsBroadcastMatcherTests
{
    private static readonly DateTime Kickoff = new(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ScoresExactMatchAtOneHundredAndKeepsHighestProgrammePerChannel()
    {
        var matcher = CreateMatcher();
        var channel = Channel(7, "Sky Sports Main Event", "Sports");
        var perfect = Programme("Sky Sports", "Premier League: Liverpool vs Manchester United", Kickoff);
        var weaker = Programme("Sky Sports", "Liverpool vs Manchester United", Kickoff.AddMinutes(5));
        var otherChannel = Channel(8, "Sky Sports Football", "Sports");
        var other = Programme("Sky Sports Football", "Manchester United vs Liverpool highlights", Kickoff.AddMinutes(30));

        var results = matcher.Match(Fixture(), Competition(), HomeTeam(), AwayTeam(),
            [new ChannelProgramme(channel, weaker), new ChannelProgramme(channel, perfect), new ChannelProgramme(otherChannel, other)]);

        var sky = Assert.Single(results, result => result.Channel.Id == 7);
        Assert.Equal(perfect, sky.Programme);
        Assert.Equal(100, sky.Confidence);
        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void DoesNotAssociateWhenOnlyOneTeamIsPresent()
    {
        var matcher = CreateMatcher();
        var programme = Programme("Sky Sports", "Liverpool live from Anfield", Kickoff);

        var results = matcher.Match(Fixture(), Competition(), HomeTeam(), AwayTeam(),
            [new ChannelProgramme(Channel(7, "Sky Sports Main Event", "Sports"), programme)]);

        Assert.Empty(results);
    }

    [Fact]
    public void DoesNotAssociateWhenProgrammeIsFarFromKickoff()
    {
        var matcher = CreateMatcher();
        var programme = Programme("Sky Sports", "Liverpool vs Manchester United", Kickoff.AddHours(5));

        var results = matcher.Match(Fixture(), Competition(), HomeTeam(), AwayTeam(),
            [new ChannelProgramme(Channel(7, "Sky Sports Main Event", "Sports"), programme)]);

        Assert.Empty(results);
    }

    [Fact]
    public void AssociatesBothTeamsWithTimingAndContextAsProvisional()
    {
        var matcher = CreateMatcher();
        var programme = Programme("Main Event", "Liverpool vs Manchester United", Kickoff.AddMinutes(10));

        var results = matcher.Match(Fixture(), Competition(), HomeTeam(), AwayTeam(),
            [new ChannelProgramme(Channel(7, "Main Event", "Sports"), programme)]);

        var result = Assert.Single(results);
        Assert.Equal(90, result.Confidence);
    }

    [Fact]
    public void NormalisesClubSuffixesAndDiacritics()
    {
        Assert.Equal("atletico madrid", TeamNameMatcher.Normalize("Atlético de Madrid"));
        Assert.Equal("paris saint germain", TeamNameMatcher.Normalize("Paris Saint-Germain FC"));
        Assert.Equal("manchester united", TeamNameMatcher.Normalize("Manchester Utd"));
        Assert.True(TeamNameMatcher.ContainsAny("live atletico madrid versus real madrid", ["Atlético de Madrid"]));
    }

    [Fact]
    public void RespectsConfigurableProvisionalThreshold()
    {
        var matcher = CreateMatcher(new SportsOptions { ProvisionalMatchThreshold = 95, AutoMatchThreshold = 99 });
        var programme = Programme("Main Event", "Liverpool vs Manchester United", Kickoff);

        var results = matcher.Match(Fixture(), Competition(), HomeTeam(), AwayTeam(),
            [new ChannelProgramme(Channel(7, "Main Event", "Sports"), programme)]);

        Assert.Empty(results);
    }

    [Fact]
    public void MatchesNonTeamGolfEventsByNameAndSportContext()
    {
        var matcher = CreateMatcher();
        var fixture = new Fixture
        {
            Id = 2,
            CompetitionId = 2,
            ScheduledAtUtc = Kickoff,
            Status = FixtureStatus.Scheduled,
            Name = "Australian Open Round 2",
            Venue = "Kingston Heath Golf Club"
        };
        var competition = new Competition { Id = 2, Name = "European Tour", Sport = "Golf" };
        var programme = Programme("Sky Sports Golf", "DP World Tour: Australian Open Round 2", Kickoff.AddMinutes(5));

        var results = matcher.Match(fixture, competition, null, null,
            [new ChannelProgramme(Channel(20, "Sky Sports Golf", "Sports"), programme)]);

        var result = Assert.Single(results);
        Assert.Equal(80, result.Confidence);
    }

    [Fact]
    public void MatchesNonTeamMotorsportEventsWithoutTeams()
    {
        var matcher = CreateMatcher();
        var fixture = new Fixture
        {
            Id = 3,
            CompetitionId = 3,
            ScheduledAtUtc = Kickoff,
            Status = FixtureStatus.Scheduled,
            Name = "Abu Dhabi Grand Prix Practice 1",
            Venue = "Yas Marina Circuit"
        };
        var competition = new Competition { Id = 3, Name = "Formula 1", Sport = "Motorsport" };
        var programme = Programme("Sky Sports F1", "Formula 1: Abu Dhabi Grand Prix Practice 1", Kickoff.AddMinutes(5));

        var results = matcher.Match(fixture, competition, null, null,
            [new ChannelProgramme(Channel(21, "Sky Sports F1", "Sports"), programme)]);

        var result = Assert.Single(results);
        Assert.Equal(90, result.Confidence);
    }

    [Fact]
    public void DoesNotMatchNonTeamEventsAgainstUnrelatedProgrammes()
    {
        var matcher = CreateMatcher();
        var fixture = new Fixture
        {
            Id = 4,
            CompetitionId = 2,
            ScheduledAtUtc = Kickoff,
            Status = FixtureStatus.Scheduled,
            Name = "Australian Open Round 2",
            Venue = "Kingston Heath Golf Club"
        };
        var competition = new Competition { Id = 2, Name = "European Tour", Sport = "Golf" };
        var programme = Programme("Main Event", "Premier League: Liverpool vs Manchester United", Kickoff);

        var results = matcher.Match(fixture, competition, null, null,
            [new ChannelProgramme(Channel(7, "Main Event", "Sports"), programme)]);

        Assert.Empty(results);
    }

    [Fact]
    public void MatchesDateOnlyDartsEventAgainstSameDayEpgSessionOnSkySportsF1()
    {
        var matcher = CreateMatcher();
        var fixture = new Fixture
        {
            Id = 5,
            CompetitionId = 5,
            ScheduledAtUtc = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc),
            HasExactStartTime = false,
            Status = FixtureStatus.Scheduled,
            Name = "Paddy Power World Darts Championship Round 3 Day 1",
            Venue = "Alexandra Palace"
        };
        var competition = new Competition { Id = 5, Name = "PDC Darts", Sport = "Darts" };
        var programme = Programme("SkySportsF1.uk",
            "PDC World Darts Championship : Day 14",
            new DateTime(2026, 12, 27, 12, 30, 0, DateTimeKind.Utc),
            "Live darts coverage");
        var skyF1 = Channel(21, "UK ★ SKY SPORTS F1 FHD", "UK ❖ SPORTS");

        var results = matcher.Match(fixture, competition, null, null,
            [new ChannelProgramme(skyF1, programme)]);

        var result = Assert.Single(results);
        Assert.Equal(skyF1.Id, result.Channel.Id);
        Assert.Equal(programme, result.Programme);
        Assert.Equal(90, result.Confidence);
    }

    [Fact]
    public void DateOnlyEventDoesNotMatchAnotherDay()
    {
        var matcher = CreateMatcher();
        var fixture = new Fixture
        {
            Id = 6,
            CompetitionId = 5,
            ScheduledAtUtc = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc),
            HasExactStartTime = false,
            Status = FixtureStatus.Scheduled,
            Name = "Paddy Power World Darts Championship Round 3 Day 1",
            Venue = "Alexandra Palace"
        };
        var competition = new Competition { Id = 5, Name = "PDC Darts", Sport = "Darts" };
        var programme = Programme("SkySportsF1.uk",
            "PDC World Darts Championship : Day 14",
            new DateTime(2026, 12, 26, 19, 0, 0, DateTimeKind.Utc),
            "Live darts coverage");

        var results = matcher.Match(fixture, competition, null, null,
            [new ChannelProgramme(Channel(21, "UK ★ SKY SPORTS F1 FHD", "UK ❖ SPORTS"), programme)]);

        Assert.Empty(results);
    }

    private static SportsBroadcastMatcher CreateMatcher(SportsOptions? options = null) =>
        new(Options.Create(options ?? new SportsOptions()));

    private static Fixture Fixture() => new()
    {
        Id = 1,
        CompetitionId = 1,
        HomeTeamId = 10,
        AwayTeamId = 11,
        ScheduledAtUtc = Kickoff,
        Status = FixtureStatus.Scheduled
    };

    private static Competition Competition() => new() { Id = 1, Name = "Premier League", Code = "PL" };

    private static Team HomeTeam() => new() { Id = 10, Name = "Liverpool FC", ShortName = "Liverpool" };

    private static Team AwayTeam() => new() { Id = 11, Name = "Manchester United FC", ShortName = "Man United" };

    private static LiveChannel Channel(int id, string name, string category) => new()
    {
        Id = id,
        ProviderId = 1,
        Name = name,
        OriginalName = name,
        Category = category,
        IsAvailable = true
    };

    private static EpgProgram Programme(string channelId, string title, DateTime start, string description = "Live football coverage") =>
        new(channelId, title, description, new DateTimeOffset(start, TimeSpan.Zero),
            new DateTimeOffset(start.AddHours(2), TimeSpan.Zero), false);
}
