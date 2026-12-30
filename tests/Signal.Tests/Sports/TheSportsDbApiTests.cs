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
                TheSportsDbLeagues = [],
                TheSportsDbRequestsPerMinute = 10_000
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
        Assert.False(golfEvent.HasExactStartTime);
        Assert.Equal("tsdb:league:4426", golfEvent.CompetitionExternalId);

        var race = Assert.Single(snapshot.Fixtures, item => item.ExternalId == "tsdb:event:2408222");
        Assert.Null(race.HomeTeamExternalId);
        Assert.Equal("Yas Marina Circuit", race.Venue);
        Assert.Equal(new DateTime(2026, 12, 4, 9, 30, 0, DateTimeKind.Utc), race.ScheduledAtUtc);
        Assert.True(race.HasExactStartTime);
        Assert.All(handler.RequestUris, uri => Assert.Contains("/api/v1/json/123/eventsday.php", uri.AbsolutePath));
    }

    [Fact]
    public async Task TreatsMidnightDartsEventsAsDateOnly()
    {
        const string darts = """
            {
              "events": [
                {
                  "idEvent": "2659998",
                  "strTimestamp": "2026-12-27T00:00:00",
                  "dateEvent": "2026-12-27",
                  "strTime": "00:00:00",
                  "strEvent": "Paddy Power World Darts Championship Round 3 Day 1",
                  "strSport": "Darts",
                  "idLeague": "4508",
                  "strLeague": "PDC Darts",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strVenue": "Alexandra Palace",
                  "strCountry": "England",
                  "strStatus": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new StubHandler(_ => darts);
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts"],
                TheSportsDbLeagues = []
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 27), new DateTime(2026, 12, 28));

        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal("tsdb:event:2659998", fixture.ExternalId);
        Assert.Equal("Paddy Power World Darts Championship Round 3 Day 1", fixture.Name);
        Assert.Equal("PDC Darts", Assert.Single(snapshot.Competitions).Name);
        Assert.Equal(new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc), fixture.ScheduledAtUtc);
        Assert.False(fixture.HasExactStartTime);
    }

    [Fact]
    public async Task ReadsEarliestSessionStartFromDartsSchedule()
    {
        const string darts = """
            {
              "events": [
                {
                  "idEvent": "2659998",
                  "strTimestamp": "2026-12-27T00:00:00",
                  "dateEvent": "2026-12-27",
                  "strTime": "00:00:00",
                  "strEvent": "Paddy Power World Darts Championship Round 3 Day 1",
                  "strSport": "Darts",
                  "idLeague": "4554",
                  "strLeague": "PDC Darts",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strVenue": "Alexandra Palace",
                  "strCountry": "England",
                  "strResult": "Afternoon Session (1230 GMT)\r\n1 Adam Gawlas v Jermaine Wattimena\r\n2 Cor Dekker v Kevin Doets\r\n3 Callan Rydz v Rob Cross\r\n\r\nEvening Session (1900 GMT)\r\n4 Martin Schindler v Krzysztof Ratajski\r\n5 Beau Greaves v Jack Drayton\r\n6 Luke Littler v Scott Williams",
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new StubHandler(_ => darts);
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts"],
                TheSportsDbLeagues = [],
                TheSportsDbRequestsPerMinute = 10_000
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 27), new DateTime(2026, 12, 28));

        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal(new DateTime(2026, 12, 27, 12, 30, 0, DateTimeKind.Utc), fixture.ScheduledAtUtc);
        // Still date-only for broadcast matching so evening broadcasts are not excluded.
        Assert.False(fixture.HasExactStartTime);

        // Every session is exposed, with ends inferred from the next session's
        // start; the final session has no known end.
        var sessions = Assert.IsAssignableFrom<IReadOnlyList<ExternalFixtureSession>>(fixture.Sessions);
        Assert.Equal(2, sessions.Count);
        Assert.Equal("Afternoon Session", sessions[0].Label);
        Assert.Equal(new DateTime(2026, 12, 27, 12, 30, 0, DateTimeKind.Utc), sessions[0].StartUtc);
        Assert.Equal(new DateTime(2026, 12, 27, 19, 0, 0, DateTimeKind.Utc), sessions[0].EndUtc);
        Assert.Equal("Evening Session", sessions[1].Label);
        Assert.Equal(new DateTime(2026, 12, 27, 19, 0, 0, DateTimeKind.Utc), sessions[1].StartUtc);
        Assert.Null(sessions[1].EndUtc);
    }

    [Fact]
    public async Task ConvertsSessionTimeZoneLabelsToUtc()
    {
        const string bstEvent = """
            {
              "events": [
                {
                  "idEvent": "2660001",
                  "strTimestamp": "2026-07-20T00:00:00",
                  "dateEvent": "2026-07-20",
                  "strTime": "00:00:00",
                  "strEvent": "World Matchplay Day 1",
                  "strSport": "Darts",
                  "idLeague": "4554",
                  "strLeague": "PDC Darts",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strResult": "Evening Session (1900 BST)\r\n1 Player A v Player B",
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new StubHandler(_ => bstEvent);
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts"],
                TheSportsDbLeagues = [],
                TheSportsDbRequestsPerMinute = 10_000
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 7, 20), new DateTime(2026, 7, 21));

        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal(new DateTime(2026, 7, 20, 18, 0, 0, DateTimeKind.Utc), fixture.ScheduledAtUtc);
        Assert.False(fixture.HasExactStartTime);

        var session = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<ExternalFixtureSession>>(fixture.Sessions));
        Assert.Equal("Evening Session", session.Label);
        Assert.Equal(new DateTime(2026, 7, 20, 18, 0, 0, DateTimeKind.Utc), session.StartUtc);
        Assert.Null(session.EndUtc);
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
                TheSportsDbLeagues = ["4482", "4481"],
                TheSportsDbRequestsPerMinute = 10_000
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
    public async Task PrioritisesTodaySportsBeforeLeaguesAndOtherDays()
    {
        var today = DateTime.UtcNow.Date;
        var handler = new StubHandler(_ => """{"events":null}""");
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts", "Golf"],
                TheSportsDbLeagues = ["4482"],
                TheSportsDbRequestsPerMinute = 10_000
            }),
            NullLogger<TheSportsDbApi>.Instance);

        await api.GetSnapshotAsync(today.AddDays(-1), today.AddDays(2));

        var requests = handler.RequestUris.Select(uri => (
            Date: QueryValue(uri, "d"),
            Sport: QueryValue(uri, "s"),
            League: QueryValue(uri, "l"))).ToArray();
        var expected = new[]
        {
            (today.ToString("yyyy-MM-dd"), "Darts", ""),
            (today.ToString("yyyy-MM-dd"), "Golf", ""),
            (today.ToString("yyyy-MM-dd"), "", "4482"),
            (today.AddDays(1).ToString("yyyy-MM-dd"), "Darts", ""),
            (today.AddDays(1).ToString("yyyy-MM-dd"), "Golf", ""),
            (today.AddDays(1).ToString("yyyy-MM-dd"), "", "4482"),
            (today.AddDays(-1).ToString("yyyy-MM-dd"), "Darts", ""),
            (today.AddDays(-1).ToString("yyyy-MM-dd"), "Golf", ""),
            (today.AddDays(-1).ToString("yyyy-MM-dd"), "", "4482")
        };
        Assert.Equal(expected, requests);
    }

    [Fact]
    public async Task SpacesRequestsInsteadOfBursting()
    {
        var handler = new StubHandler(_ => """{"events":null}""");
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts", "Golf"],
                TheSportsDbLeagues = [],
                // 600 per minute is one request every 100ms.
                TheSportsDbRequestsPerMinute = 600
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var started = System.Diagnostics.Stopwatch.StartNew();
        await api.GetSnapshotAsync(new DateTime(2026, 12, 27), new DateTime(2026, 12, 28));
        started.Stop();

        Assert.Equal(2, handler.RequestUris.Count);
        Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(90),
            $"Expected spaced requests but finished in {started.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public async Task PausesTheSportsDbOnRateLimitAndKeepsEarlierResults()
    {
        const string darts = """
            {
              "events": [
                {
                  "idEvent": "2659998",
                  "strTimestamp": "2026-12-27T00:00:00",
                  "dateEvent": "2026-12-27",
                  "strTime": "00:00:00",
                  "strEvent": "Paddy Power World Darts Championship Round 3 Day 1",
                  "strSport": "Darts",
                  "idLeague": "4554",
                  "strLeague": "PDC Darts",
                  "strHomeTeam": null,
                  "strAwayTeam": null,
                  "idHomeTeam": null,
                  "idAwayTeam": null,
                  "strPostponed": "no"
                }
              ]
            }
            """;
        var handler = new SequenceHandler(
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(darts, Encoding.UTF8, "application/json")
            },
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60)) }
            });
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts", "Golf"],
                TheSportsDbLeagues = ["4482"],
                TheSportsDbRequestsPerMinute = 10_000,
                TheSportsDbMaxRateLimitPauses = 0
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1));

        // Darts succeeded before golf hit the rate limit; the remaining
        // requests are skipped instead of retrying for minutes.
        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal("tsdb:event:2659998", fixture.ExternalId);
        Assert.Equal(2, handler.CallCount);

        var second = await api.GetSnapshotAsync(DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1));
        Assert.Empty(second.Fixtures);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task StopsAfterMaxRateLimitPausesAndKeepsEarlierResults()
    {
        const string darts = """
            {
              "events": [
                {
                  "idEvent": "2659998",
                  "strTimestamp": "2026-12-27T00:00:00",
                  "dateEvent": "2026-12-27",
                  "strTime": "00:00:00",
                  "strEvent": "Paddy Power World Darts Championship Round 3 Day 1",
                  "strSport": "Darts",
                  "idLeague": "4554",
                  "strLeague": "PDC Darts",
                  "idHomeTeam": null,
                  "idAwayTeam": null
                }
              ]
            }
            """;
        var handler = new SequenceHandler(
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(darts, Encoding.UTF8, "application/json")
            },
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero) }
            });
        var api = new TheSportsDbApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions
            {
                TheSportsDbBaseUrl = "https://sports.test",
                TheSportsDbSports = ["Darts", "Golf"],
                TheSportsDbLeagues = [],
                TheSportsDbRequestsPerMinute = 10_000,
                TheSportsDbMaxRateLimitPauses = 2
            }),
            NullLogger<TheSportsDbApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1));

        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal("tsdb:event:2659998", fixture.ExternalId);
        // One darts call followed by an initial 429 and two retries for golf.
        Assert.Equal(4, handler.CallCount);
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
                TheSportsDbLeagues = [],
                TheSportsDbRequestsPerMinute = 10_000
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
        public List<Uri> RequestUris { get; } = [];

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
