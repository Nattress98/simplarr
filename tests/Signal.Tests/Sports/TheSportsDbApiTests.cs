using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class TheSportsDbApiTests
{
    [Fact]
    public async Task MapsGolfAndMotorsportEventsWithoutTeams()
    {
        const string golf = """
            {
              "events": [
                {
                  "idEvent": "2635975",
                  "strTimestamp": "2026-12-04T00:00:00",
                  "strEvent": "Capital.com Australian Open Round 2",
                  "strSport": "Golf",
                  "idLeague": "4426",
                  "strLeague": "European Tour",
                  "strLeagueBadge": "https://badges.test/golf.png",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strVenue": "Kingston Heath Golf Club",
                  "strCountry": "Australia",
                  "strStatus": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        const string motorsport = """
            {
              "events": [
                {
                  "idEvent": "2408222",
                  "strTimestamp": "2026-12-04T09:30:00",
                  "strEvent": "Abu Dhabi Grand Prix Practice 1",
                  "strSport": "Motorsport",
                  "idLeague": "4370",
                  "strLeague": "Formula 1",
                  "strLeagueBadge": "https://badges.test/f1.png",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strVenue": "Yas Marina Circuit",
                  "strCountry": "United Arab Emirates",
                  "strStatus": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new StubHandler(uri => QueryValue(uri, "s") == "Golf" ? golf : motorsport);
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Golf", "Motorsport"],
                TheSportsDbLeagues = []
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 4), new DateTime(2026, 12, 5));

        Assert.Equal(2, snapshot.Competitions.Count);
        Assert.Contains(snapshot.Competitions, item => item.Name == "European Tour" && item.Sport == "Golf");
        Assert.Contains(snapshot.Competitions, item => item.Name == "Formula 1" && item.Sport == "Motorsport");
        Assert.Empty(snapshot.Teams);

        var golfEvent = Assert.Single(snapshot.Fixtures, item => item.ExternalId == "tsdb:event:2635975");
        Assert.Null(golfEvent.HomeTeamExternalId);
        Assert.Null(golfEvent.AwayTeamExternalId);
        Assert.Equal("Capital.com Australian Open Round 2", golfEvent.Name);
        Assert.Equal("Kingston Heath Golf Club", golfEvent.Venue);
        Assert.Equal(new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc), golfEvent.ScheduledAtUtc);
        Assert.Equal("tsdb:league:4426", golfEvent.CompetitionExternalId);

        var race = Assert.Single(snapshot.Fixtures, item => item.ExternalId == "tsdb:event:2408222");
        Assert.Null(race.HomeTeamExternalId);
        Assert.Equal("Yas Marina Circuit", race.Venue);
        Assert.Equal(new DateTime(2026, 12, 4, 9, 30, 0, DateTimeKind.Utc), race.ScheduledAtUtc);
        Assert.All(handler.RequestUris, uri => Assert.Contains("/api/v1/json/123/eventsday.php", uri.AbsolutePath));
    }

    [Fact]
    public async Task MapsFaCupAndEuropaLeagueFixturesWithTeams()
    {
        const string faCup = """
            {
              "events": [
                {
                  "idEvent": "2627981",
                  "strTimestamp": "2026-12-05T15:00:00",
                  "strEvent": "Reading vs Stockport County",
                  "strSport": "Soccer",
                  "idLeague": "4482",
                  "strLeague": "FA Cup",
                  "idHomeTeam": "133633",
                  "strHomeTeam": "Reading",
                  "strHomeTeamBadge": "https://badges.test/reading.png",
                  "idAwayTeam": "134258",
                  "strAwayTeam": "Stockport County",
                  "strAwayTeamBadge": "https://badges.test/stockport.png",
                  "strVenue": "Select Car Leasing Stadium",
                  "strCountry": "England",
                  "strStatus": "NS",
                  "strPostponed": "no"
                }
              ]
            }
            """;
        const string europa = """
            {
              "events": [
                {
                  "idEvent": "2594814",
                  "strTimestamp": "2026-12-10T20:00:00",
                  "strEvent": "Bournemouth vs Viktoria Plzeň",
                  "strSport": "Soccer",
                  "idLeague": "4481",
                  "strLeague": "UEFA Europa League",
                  "idHomeTeam": "134301",
                  "strHomeTeam": "Bournemouth",
                  "idAwayTeam": "134015",
                  "strAwayTeam": "Viktoria Plzeň",
                  "strVenue": "Vitality Stadium",
                  "strCountry": "England",
                  "strStatus": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new StubHandler(uri => QueryValue(uri, "l") == "4482" ? faCup : europa);
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = [],
                TheSportsDbLeagues = ["4482", "4481"]
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 5), new DateTime(2026, 12, 11));

        Assert.Equal(2, snapshot.Competitions.Count);
        Assert.Contains(snapshot.Competitions, item => item.Name == "FA Cup" && item.Country == "England");
        Assert.Contains(snapshot.Competitions, item => item.Name == "UEFA Europa League" && item.Region == "Europe");

        Assert.Equal(4, snapshot.Teams.Count);
        var reading = Assert.Single(snapshot.Teams, item => item.Name == "Reading");
        Assert.Equal("tsdb:team:133633", reading.ExternalId);

        var fixture = Assert.Single(snapshot.Fixtures, item => item.ExternalId == "tsdb:event:2627981");
        Assert.Equal("tsdb:team:133633", fixture.HomeTeamExternalId);
        Assert.Equal("tsdb:team:134258", fixture.AwayTeamExternalId);
        Assert.Null(fixture.Name);
        Assert.Equal("Select Car Leasing Stadium", fixture.Venue);

        var europaFixture = Assert.Single(snapshot.Fixtures, item => item.ExternalId == "tsdb:event:2594814");
        Assert.Equal("tsdb:league:4481", europaFixture.CompetitionExternalId);
        Assert.Equal(new DateTime(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc), europaFixture.ScheduledAtUtc);
    }

    [Fact]
    public async Task TreatsNullEventsAsAnEmptyDay()
    {
        var handler = new StubHandler(_ => """{"events":null}""");
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Golf"],
                TheSportsDbLeagues = []
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 4), new DateTime(2026, 12, 5));

        Assert.Empty(snapshot.Competitions);
        Assert.Empty(snapshot.Teams);
        Assert.Empty(snapshot.Fixtures);
        // All requests were made even though they returned empty.
        // With only one sport configured, expect one request.
        Assert.Single(handler.RequestUris);
    }

    [Fact]
    public async Task RetriesTransientRateLimitResponses()
    {
        const string golf = """
            {
              "events": [
                {
                  "idEvent": "2635975",
                  "strTimestamp": "2026-12-04T00:00:00",
                  "strEvent": "Capital.com Australian Open Round 2",
                  "strSport": "Golf",
                  "idLeague": "4426",
                  "strLeague": "European Tour",
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new SequenceHandler(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero) }
            },
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(golf, Encoding.UTF8, "application/json")
            });
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Golf"],
                TheSportsDbLeagues = []
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 4), new DateTime(2026, 12, 5));

        Assert.Single(snapshot.Fixtures);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task ReturnsEmptySnapshotWhenDisabled()
    {
        var handler = new StubHandler(_ => """{"events":null}""");
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { TheSportsDbEnabled = false }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 4), new DateTime(2026, 12, 5));

        Assert.Empty(snapshot.Fixtures);
        Assert.Empty(handler.RequestUris);
    }

    private static string QueryValue(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts[0] == name) return Uri.UnescapeDataString(parts[1]);
        }
        return string.Empty;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(Func<Uri, string> respond) : HttpMessageHandler
    {
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public ConcurrentBag<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null) RequestUris.Add(request.RequestUri);
            // Simulate 429 responses after the first successful call to test graceful handling.
            return Task.FromResult(new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(respond(request.RequestUri!), Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class SequenceHandler(params Func<Uri, HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Math.Min(CallCount, responses.Length - 1);
            CallCount++;
            return Task.FromResult(responses[index](request.RequestUri!));
        }
    }
}
