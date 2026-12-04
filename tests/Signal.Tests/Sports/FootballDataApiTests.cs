using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class FootballDataApiTests
{
    [Fact]
    public async Task MapsFootballDataMatchesIntoProviderNeutralSnapshot()
    {
        const string payload = """
            {
              "matches": [
                {
                  "id": 419321,
                  "utcDate": "2026-12-05T15:00:00Z",
                  "status": "IN_PLAY",
                  "competition": { "id": 2021, "name": "Premier League", "code": "PL", "emblem": "https://crests.test/pl.png" },
                  "homeTeam": { "id": 64, "name": "Liverpool FC", "shortName": "Liverpool", "crest": "https://crests.test/liverpool.png" },
                  "awayTeam": { "id": 66, "name": "Manchester United FC", "shortName": "Man United", "crest": null },
                  "score": { "fullTime": { "home": 2, "away": 1 } }
                }
              ]
            }
            """;
        var handler = new StubHandler(payload);
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 5), new DateTime(2026, 12, 6));

        var competition = Assert.Single(snapshot.Competitions);
        Assert.Equal("fd:2021", competition.ExternalId);
        Assert.Equal("Premier League", competition.Name);
        Assert.Equal("England", competition.Country);
        Assert.Equal("Europe", competition.Region);

        Assert.Equal(2, snapshot.Teams.Count);
        Assert.Contains(snapshot.Teams, team => team.ExternalId == "fd:64" && team.Name == "Liverpool FC");
        Assert.Contains(snapshot.Teams, team => team.ExternalId == "fd:66" && team.ShortName == "Man United");

        var fixture = Assert.Single(snapshot.Fixtures);
        Assert.Equal("fd:419321", fixture.ExternalId);
        Assert.Equal("fd:2021", fixture.CompetitionExternalId);
        Assert.Equal("fd:64", fixture.HomeTeamExternalId);
        Assert.Equal("fd:66", fixture.AwayTeamExternalId);
        Assert.Equal(FixtureStatus.Live, fixture.Status);
        Assert.Equal(2, fixture.HomeScore);
        Assert.Equal(1, fixture.AwayScore);
        Assert.Equal(new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc), fixture.ScheduledAtUtc);
        Assert.Contains("dateFrom=2026-12-05", handler.LastRequestUri!.Query);
        Assert.Equal("test-key", handler.LastAuthToken);
    }

    [Fact]
    public async Task MapsFaCupAndConferenceLeagueAreas()
    {
        const string payload = """
            {
              "matches": [
                {
                  "id": 500001,
                  "utcDate": "2026-12-10T19:45:00Z",
                  "status": "SCHEDULED",
                  "competition": { "id": 2055, "name": "FA Cup", "code": "FAC" },
                  "homeTeam": { "id": 1, "name": "Wimborne Town FC" },
                  "awayTeam": { "id": 2, "name": "Bradford City FC" }
                },
                {
                  "id": 500002,
                  "utcDate": "2026-12-10T20:00:00Z",
                  "status": "SCHEDULED",
                  "competition": { "id": 2154, "name": "UEFA Conference League", "code": "UCL" },
                  "homeTeam": { "id": 3, "name": "Fiorentina" },
                  "awayTeam": { "id": 4, "name": "Rapid Wien" }
                }
              ]
            }
            """;
        var handler = new StubHandler(payload);
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 10), new DateTime(2026, 12, 11));

        var faCup = Assert.Single(snapshot.Competitions, item => item.Code == "FAC");
        Assert.Equal("England", faCup.Country);
        Assert.Equal("Europe", faCup.Region);
        var conference = Assert.Single(snapshot.Competitions, item => item.Code == "UCL");
        Assert.Equal("Europe", conference.Country);
        Assert.Equal("Europe", conference.Region);
        Assert.Equal(2, snapshot.Fixtures.Count);
    }

    [Fact]
    public async Task ReturnsEmptySnapshotWithoutCallingTheApiWhenNoKeyIsConfigured()
    {
        var handler = new StubHandler("{}");
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions()),
            NullLogger<FootballDataApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(DateTime.UtcNow, DateTime.UtcNow.AddDays(1));

        Assert.Empty(snapshot.Competitions);
        Assert.Empty(snapshot.Teams);
        Assert.Empty(snapshot.Fixtures);
        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task SurfacesRateLimitAsProviderException()
    {
        var handler = new StubHandler("{}") { StatusCode = HttpStatusCode.TooManyRequests };
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        var exception = await Assert.ThrowsAsync<SportsProviderException>(() =>
            api.GetSnapshotAsync(DateTime.UtcNow, DateTime.UtcNow.AddDays(1)));
        Assert.Contains("rate limit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SplitsRequestsIntoProviderCompatibleWindows()
    {
        var handler = new StubHandler("{}");
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        await api.GetSnapshotAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));

        Assert.Equal(3, handler.RequestUris.Count);
        foreach (var uri in handler.RequestUris)
        {
            var from = DateTime.ParseExact(QueryValue(uri, "dateFrom"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var to = DateTime.ParseExact(QueryValue(uri, "dateTo"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Assert.InRange((to - from).TotalDays, 0, FootballDataApi.MaxWindowDays);
        }
        Assert.Equal("2026-12-01", QueryValue(handler.RequestUris[0], "dateFrom"));
        Assert.Equal("2026-12-31", QueryValue(handler.RequestUris[^1], "dateTo"));
    }

    [Fact]
    public async Task DeduplicatesRecordsReturnedByOverlappingWindows()
    {
        const string payload = """
            {
              "matches": [
                {
                  "id": 419321,
                  "utcDate": "2026-12-05T15:00:00Z",
                  "status": "SCHEDULED",
                  "competition": { "id": 2021, "name": "Premier League", "code": "PL" },
                  "homeTeam": { "id": 64, "name": "Liverpool FC" },
                  "awayTeam": { "id": 66, "name": "Manchester United FC" }
                }
              ]
            }
            """;
        var handler = new StubHandler(payload);
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        var snapshot = await api.GetSnapshotAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 25));

        Assert.True(handler.RequestUris.Count > 1);
        Assert.Single(snapshot.Competitions);
        Assert.Equal(2, snapshot.Teams.Count);
        Assert.Single(snapshot.Fixtures);
    }

    [Fact]
    public async Task IncludesProviderMessageWhenTheRequestIsRejected()
    {
        const string payload = """{ "message": "Specified period must not exceed 10 days.", "errorCode": 400 }""";
        var handler = new StubHandler(payload) { StatusCode = HttpStatusCode.BadRequest };
        var api = new FootballDataApi(
            new StubHttpClientFactory(handler),
            Options.Create(new SportsOptions { FootballDataApiKey = "test-key" }),
            NullLogger<FootballDataApi>.Instance);

        var exception = await Assert.ThrowsAsync<SportsProviderException>(() =>
            api.GetSnapshotAsync(DateTime.UtcNow, DateTime.UtcNow.AddDays(1)));
        Assert.Contains("400", exception.Message);
        Assert.Contains("Specified period must not exceed 10 days.", exception.Message);
    }

    private static string QueryValue(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts[0] == name) return Uri.UnescapeDataString(parts[1]);
        }
        throw new InvalidOperationException($"Query parameter '{name}' was not present.");
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(string payload) : HttpMessageHandler
    {
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public List<Uri> RequestUris { get; } = [];
        public Uri? LastRequestUri => RequestUris.LastOrDefault();
        public string? LastAuthToken { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null) RequestUris.Add(request.RequestUri);
            LastAuthToken = request.Headers.TryGetValues("X-Auth-Token", out var values) ? values.FirstOrDefault() : null;
            return Task.FromResult(new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }
}
