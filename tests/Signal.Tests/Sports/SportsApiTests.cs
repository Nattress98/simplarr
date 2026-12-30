using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class SportsApiTests
{
    [Fact]
    public async Task SyncsFixturesAndMatchesEpgBroadcastsIdempotently()
    {
        await using var factory = new SportsApiFactory();
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);

        var sync = await client.PostAsync("/api/v1/sports/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var syncResult = await sync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(syncResult.GetProperty("providerConfigured").GetBoolean());
        Assert.Equal(1, syncResult.GetProperty("fixtureCount").GetInt32());
        Assert.Equal(1, syncResult.GetProperty("broadcastCount").GetInt32());

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        var fixture = page.GetProperty("items")[0];
        Assert.Equal("Liverpool FC", fixture.GetProperty("homeTeam").GetProperty("name").GetString());
        Assert.Equal("Manchester United FC", fixture.GetProperty("awayTeam").GetProperty("name").GetString());
        var broadcast = Assert.Single(fixture.GetProperty("broadcasts").EnumerateArray());
        Assert.Equal("Sky Sports Main Event", broadcast.GetProperty("channelName").GetString());
        Assert.Equal("English", broadcast.GetProperty("language").GetString());
        Assert.Equal("HD", broadcast.GetProperty("quality").GetString());
        Assert.Equal(100, broadcast.GetProperty("matchConfidence").GetInt32());
        Assert.False(broadcast.GetProperty("isProvisional").GetBoolean());
        Assert.DoesNotContain("streamUrl", page.ToString(), StringComparison.OrdinalIgnoreCase);

        var fixtureId = fixture.GetProperty("id").GetInt32();
        var english = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts?language=English");
        Assert.Single(english.EnumerateArray());
        var french = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts?language=French");
        Assert.Empty(french.EnumerateArray());

        var secondSync = await client.PostAsync("/api/v1/sports/sync", null);
        Assert.Equal(HttpStatusCode.OK, secondSync.StatusCode);
        var secondResult = await secondSync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, secondResult.GetProperty("fixtureCount").GetInt32());
        Assert.Equal(1, secondResult.GetProperty("broadcastCount").GetInt32());

        var after = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.Equal(1, after.GetProperty("totalCount").GetInt32());
        Assert.Single(after.GetProperty("items")[0].GetProperty("broadcasts").EnumerateArray());

        var teamFixtures = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/teams/{fixture.GetProperty("homeTeam").GetProperty("id").GetInt32()}/fixtures");
        Assert.Equal(1, teamFixtures.GetProperty("totalCount").GetInt32());

        var competitions = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/competitions");
        Assert.Equal("Premier League", competitions.GetProperty("items")[0].GetProperty("name").GetString());

        var search = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/search?q=Liverpool");
        Assert.Equal(1, search.GetProperty("teams").GetArrayLength());
        Assert.Equal(1, search.GetProperty("fixtures").GetArrayLength());
    }

    [Fact]
    public async Task LiveAndLanguageFiltersUseFixtureStatusAndBroadcastMetadata()
    {
        await using var factory = new SportsApiFactory(live: true);
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await client.PostAsync("/api/v1/sports/sync", null);
        await SetFixtureStatusAsync(factory, FixtureStatus.Live, DateTime.UtcNow.AddMinutes(-30));

        var live = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures/live");
        Assert.Equal(1, live.GetProperty("totalCount").GetInt32());
        Assert.Equal("Live", live.GetProperty("items")[0].GetProperty("status").GetString());

        var german = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?language=German");
        Assert.Equal(0, german.GetProperty("totalCount").GetInt32());
        var english = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?language=English&quality=HD");
        Assert.Equal(1, english.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task DerivesSoccerStatusFromKickoffWithoutRefreshingProvider()
    {
        await using var factory = new SportsApiFactory();
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await client.PostAsync("/api/v1/sports/sync", null);

        await SetFixtureStatusAsync(factory, FixtureStatus.Scheduled, DateTime.UtcNow.AddMinutes(-30));
        var upcomingStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.Equal("Live", upcomingStatus.GetProperty("items")[0].GetProperty("status").GetString());
        var live = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures/live");
        Assert.Equal(1, live.GetProperty("totalCount").GetInt32());

        await SetFixtureStatusAsync(factory, FixtureStatus.Live, DateTime.UtcNow.AddMinutes(-160));
        var finishedStatus = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/sports/fixtures?from={DateTime.UtcNow.Date.AddDays(-1):yyyy-MM-dd}&to={DateTime.UtcNow.Date.AddDays(1):yyyy-MM-dd}");
        Assert.Equal("Finished", finishedStatus.GetProperty("items")[0].GetProperty("status").GetString());
        var finished = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/sports/fixtures?status=Finished&from={DateTime.UtcNow.Date.AddDays(-1):yyyy-MM-dd}&to={DateTime.UtcNow.Date.AddDays(1):yyyy-MM-dd}");
        Assert.Equal(1, finished.GetProperty("totalCount").GetInt32());
        var noLongerLive = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures/live");
        Assert.Equal(0, noLongerLive.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, factory.Services.GetRequiredService<SportsTestData>().SnapshotCalls);
    }

    [Fact]
    public async Task FixturesDefaultToTodayAndSupportDayPaging()
    {
        var extraKickoff = DateTime.UtcNow.Date.AddDays(2).AddHours(18);
        await using var factory = new SportsApiFactory(extraKickoff: extraKickoff);
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await client.PostAsync("/api/v1/sports/sync", null);

        var today = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.Equal(1, today.GetProperty("totalCount").GetInt32());
        Assert.Equal(DateTime.UtcNow.Date, today.GetProperty("items")[0].GetProperty("scheduledAtUtc").GetDateTime().Date);

        var later = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures?date={extraKickoff:yyyy-MM-dd}");
        Assert.Equal(1, later.GetProperty("totalCount").GetInt32());
        Assert.Equal(extraKickoff, later.GetProperty("items")[0].GetProperty("scheduledAtUtc").GetDateTime());

        var empty = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures?date={DateTime.UtcNow.Date.AddDays(1):yyyy-MM-dd}");
        Assert.Equal(0, empty.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task SyncWithDateFetchesThatSingleDay()
    {
        await using var factory = new SportsApiFactory();
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);

        var response = await client.PostAsJsonAsync("/api/v1/sports/sync", new { date = "2026-12-10" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = factory.Services.GetRequiredService<SportsTestData>();
        Assert.Equal(new DateTime(2026, 12, 10), data.LastFromUtc);
        Assert.Equal(new DateTime(2026, 12, 11), data.LastToUtc);
    }

    [Fact]
    public async Task ListsEveryMatchedBroadcastForAFixture()
    {
        await using var factory = new SportsApiFactory();
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await SeedChannelAsync(factory, name: "Sky Sports Premier League", quality: "FHD", externalId: "sports-2");

        var sync = await client.PostAsync("/api/v1/sports/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var syncResult = await sync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, syncResult.GetProperty("broadcastCount").GetInt32());

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        var fixture = page.GetProperty("items")[0];
        var broadcasts = fixture.GetProperty("broadcasts").EnumerateArray().ToArray();
        Assert.Equal(2, broadcasts.Length);
        Assert.Equal(
            new[] { "Sky Sports Premier League", "Sky Sports Main Event" },
            broadcasts.Select(item => item.GetProperty("channelName").GetString()).ToArray());
        Assert.All(broadcasts, item => Assert.Equal(100, item.GetProperty("matchConfidence").GetInt32()));
        Assert.All(broadcasts, item => Assert.False(item.GetProperty("isProvisional").GetBoolean()));

        var fixtureId = fixture.GetProperty("id").GetInt32();
        var all = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts");
        Assert.Equal(2, all.GetArrayLength());
    }

    [Fact]
    public async Task PrioritisesFavouriteChannelsInBroadcastLists()
    {
        await using var factory = new SportsApiFactory();
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await SeedChannelAsync(factory, name: "Sky Sports Premier League", quality: "FHD", externalId: "sports-2");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var channel = await db.Channels.SingleAsync(item => item.ExternalId == "sports-1");
            db.UserChannelStates.Add(new UserChannelState
            {
                WorkspaceId = "shared",
                ChannelId = channel.Id,
                IsFavorite = true
            });
            await db.SaveChangesAsync();
        }

        await client.PostAsync("/api/v1/sports/sync", null);

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        var fixture = page.GetProperty("items")[0];
        var broadcasts = fixture.GetProperty("broadcasts").EnumerateArray().ToArray();
        Assert.Equal(2, broadcasts.Length);
        Assert.Equal("Sky Sports Main Event", broadcasts[0].GetProperty("channelName").GetString());
        Assert.True(broadcasts[0].GetProperty("isFavorite").GetBoolean());
        Assert.False(broadcasts[1].GetProperty("isFavorite").GetBoolean());

        var fixtureId = fixture.GetProperty("id").GetInt32();
        var all = await client.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts");
        Assert.Equal("Sky Sports Main Event", all[0].GetProperty("channelName").GetString());
    }

    [Fact]
    public async Task SyncsDateOnlyDartsFixtureAndMatchesSameDayGuideSession()
    {
        await using var factory = new SportsApiFactory(dartsEvent: true);
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory, name: "UK ★ SKY SPORTS F1 FHD", quality: "FHD", externalId: "sports-f1");

        var sync = await client.PostAsync("/api/v1/sports/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var syncResult = await sync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, syncResult.GetProperty("broadcastCount").GetInt32());

        var darts = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?sport=Darts");
        Assert.Equal(1, darts.GetProperty("totalCount").GetInt32());
        var fixture = darts.GetProperty("items")[0];
        Assert.False(fixture.GetProperty("hasExactStartTime").GetBoolean());
        Assert.Equal(DateTime.UtcNow.Date, fixture.GetProperty("scheduledAtUtc").GetDateTime().Date);

        // All sessions are exposed with their start/end times.
        var sessions = fixture.GetProperty("sessions").EnumerateArray().ToArray();
        Assert.Equal(2, sessions.Length);
        Assert.Equal("Afternoon Session", sessions[0].GetProperty("label").GetString());
        Assert.Equal(DateTime.UtcNow.Date.AddHours(12).AddMinutes(30), sessions[0].GetProperty("startUtc").GetDateTime());
        Assert.Equal(DateTime.UtcNow.Date.AddHours(19), sessions[0].GetProperty("endUtc").GetDateTime());
        Assert.Equal("Evening Session", sessions[1].GetProperty("label").GetString());
        Assert.Equal(DateTime.UtcNow.Date.AddHours(19), sessions[1].GetProperty("startUtc").GetDateTime());
        Assert.Equal(JsonValueKind.Null, sessions[1].GetProperty("endUtc").ValueKind);

        var broadcast = Assert.Single(fixture.GetProperty("broadcasts").EnumerateArray());
        Assert.Equal("UK ★ SKY SPORTS F1 FHD", broadcast.GetProperty("channelName").GetString());
        Assert.Equal(DateTime.UtcNow.Date.AddHours(12).AddMinutes(30), broadcast.GetProperty("startUtc").GetDateTime());
    }

    [Fact]
    public async Task SyncReportsWhenNoProviderIsConfigured()
    {
        await using var factory = new SportsApiFactory(configured: false);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/v1/sports/sync", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(result.GetProperty("providerConfigured").GetBoolean());
        Assert.Equal(0, result.GetProperty("fixtureCount").GetInt32());
    }

    [Fact]
    public async Task SupportsNonTeamEventsAndSportFilters()
    {
        await using var factory = new SportsApiFactory(sportEvent: true);
        using var client = factory.CreateClient();
        await SeedChannelAsync(factory);
        await client.PostAsync("/api/v1/sports/sync", null);

        var golf = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?sport=Golf");
        Assert.Equal(1, golf.GetProperty("totalCount").GetInt32());
        var eventItem = golf.GetProperty("items")[0];
        Assert.Equal("Golf", eventItem.GetProperty("sport").GetString());
        Assert.Equal(JsonValueKind.Null, eventItem.GetProperty("homeTeam").ValueKind);
        Assert.Equal(JsonValueKind.Null, eventItem.GetProperty("awayTeam").ValueKind);
        Assert.Equal("Capital.com Australian Open Round 2", eventItem.GetProperty("name").GetString());
        Assert.Equal("Kingston Heath Golf Club", eventItem.GetProperty("venue").GetString());
        Assert.Empty(eventItem.GetProperty("broadcasts").EnumerateArray());

        var sports = golf.GetProperty("sports").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("Soccer", sports);
        Assert.Contains("Golf", sports);

        var soccer = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?sport=Soccer");
        Assert.Equal(1, soccer.GetProperty("totalCount").GetInt32());
        Assert.Equal("Premier League", soccer.GetProperty("items")[0].GetProperty("competitionName").GetString());

        // The multiselect dropdown sends a comma-separated list; both sports must match.
        var multiselect = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?sport=Golf,Soccer");
        Assert.Equal(2, multiselect.GetProperty("totalCount").GetInt32());
        var multiselectSports = multiselect.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("sport").GetString()).ToArray();
        Assert.Contains("Golf", multiselectSports);
        Assert.Contains("Soccer", multiselectSports);

        var singleFromList = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures?sport=Golf");
        Assert.Equal(1, singleFromList.GetProperty("totalCount").GetInt32());

        var golfCompetition = await client.GetFromJsonAsync<JsonElement>("/api/v1/sports/competitions?sport=Golf");
        Assert.Equal(1, golfCompetition.GetProperty("totalCount").GetInt32());
        Assert.Equal("European Tour", golfCompetition.GetProperty("items")[0].GetProperty("name").GetString());

        // The competition dropdown is also a multiselect and sends a comma-separated id list.
        var competitionIds = soccer.GetProperty("competitions").EnumerateArray()
            .ToDictionary(
                item => item.GetProperty("name").GetString()!,
                item => item.GetProperty("id").GetInt32());
        var soccerId = competitionIds["Premier League"];
        var golfId = competitionIds["European Tour"];

        var competitionMulti = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/sports/fixtures?competitionId={soccerId},{golfId}");
        Assert.Equal(2, competitionMulti.GetProperty("totalCount").GetInt32());

        var competitionSingle = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/sports/fixtures?competitionId={golfId}");
        Assert.Equal(1, competitionSingle.GetProperty("totalCount").GetInt32());
        Assert.Equal("European Tour", competitionSingle.GetProperty("items")[0].GetProperty("competitionName").GetString());
    }

    [Fact]
    public async Task BroadcastsAreFilteredToEachUsersOwnChannels()
    {
        await using var factory = new SportsApiFactory(authenticationEnabled: true);
        using var admin = factory.CreateClient();
        var adminRegistration = await admin.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, adminRegistration.StatusCode);
        var adminId = (await adminRegistration.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        await SignInAsync(admin, "admin@example.test", "Admin!Password123");

        using var user = factory.CreateClient();
        var userRegistration = await user.PostAsJsonAsync("/api/v1/auth/register", new { email = "user@example.test", password = "User!Password123" });
        Assert.Equal(HttpStatusCode.Created, userRegistration.StatusCode);
        var userId = (await userRegistration.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        await SignInAsync(user, "user@example.test", "User!Password123");

        await SeedChannelAsync(factory, name: "Admin Sports", externalId: "admin-sports", ownerUserId: adminId);
        await SeedChannelAsync(factory, name: "User Sports", externalId: "user-sports", ownerUserId: userId);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync("/api/v1/sports/sync", null)).StatusCode);
        var sync = await admin.PostAsync("/api/v1/sports/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var syncResult = await sync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, syncResult.GetProperty("broadcastCount").GetInt32());

        var adminPage = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        var adminFixture = Assert.Single(adminPage.GetProperty("items").EnumerateArray());
        var adminBroadcast = Assert.Single(adminFixture.GetProperty("broadcasts").EnumerateArray());
        Assert.Equal("Admin Sports", adminBroadcast.GetProperty("channelName").GetString());

        var userPage = await user.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        var userFixture = Assert.Single(userPage.GetProperty("items").EnumerateArray());
        var userBroadcast = Assert.Single(userFixture.GetProperty("broadcasts").EnumerateArray());
        Assert.Equal("User Sports", userBroadcast.GetProperty("channelName").GetString());

        var userChannelId = userBroadcast.GetProperty("channelId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await user.PutAsJsonAsync($"/api/v1/channels/{userChannelId}/favorite", new { isFavorite = true })).StatusCode);

        var userFixtures = await user.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.True(userFixtures.GetProperty("items")[0].GetProperty("broadcasts")[0].GetProperty("isFavorite").GetBoolean());
        var adminFixtures = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sports/fixtures");
        Assert.False(adminFixtures.GetProperty("items")[0].GetProperty("broadcasts")[0].GetProperty("isFavorite").GetBoolean());

        var fixtureId = adminFixture.GetProperty("id").GetInt32();
        var adminBroadcasts = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts");
        Assert.Equal("Admin Sports", Assert.Single(adminBroadcasts.EnumerateArray()).GetProperty("channelName").GetString());
        var userBroadcasts = await user.GetFromJsonAsync<JsonElement>($"/api/v1/sports/fixtures/{fixtureId}/broadcasts");
        Assert.Equal("User Sports", Assert.Single(userBroadcasts.EnumerateArray()).GetProperty("channelName").GetString());
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static async Task SeedChannelAsync(
        SportsApiFactory factory,
        string name = "Sky Sports Main Event",
        string language = "English",
        string quality = "HD",
        string externalId = "sports-1",
        string? ownerUserId = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        var provider = await db.Providers.FirstOrDefaultAsync(item => item.Name == "Test IPTV" && item.OwnerUserId == ownerUserId);
        if (provider is null)
        {
            provider = new IptvProvider
            {
                Name = "Test IPTV",
                Type = "m3u",
                ProtectedCredentials = "unused",
                OwnerUserId = ownerUserId,
                CreatedAtUtc = DateTime.UtcNow
            };
            db.Providers.Add(provider);
            await db.SaveChangesAsync();
        }
        db.Channels.Add(new LiveChannel
        {
            ProviderId = provider.Id,
            SyncKey = $"sports-test-{externalId}",
            ExternalId = externalId,
            OriginalName = name,
            Name = name,
            Category = "Sports",
            Language = language,
            Quality = quality,
            EpgChannelId = $"sports.{externalId}",
            SearchText = $"{name} sports".ToLowerInvariant(),
            ProtectedStreamUrl = "unused",
            IsAvailable = true
        });
        await db.SaveChangesAsync();
    }

    private static async Task SetFixtureStatusAsync(SportsApiFactory factory, string status, DateTime scheduledAtUtc)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        var fixture = await db.Fixtures.SingleAsync();
        fixture.Status = status;
        fixture.ScheduledAtUtc = scheduledAtUtc;
        await db.SaveChangesAsync();
    }

    private sealed class SportsTestData
    {
        public DateTime Kickoff { get; } = DateTime.UtcNow.Date.AddHours(20);
        public DateTime? ExtraKickoff { get; init; }
        public bool Live { get; init; }
        public bool Configured { get; init; } = true;
        public bool SportEvent { get; init; }
        public bool DartsEvent { get; init; }
        public DateTime? LastFromUtc { get; set; }
        public DateTime? LastToUtc { get; set; }
        public int SnapshotCalls { get; set; }
    }

    private sealed class FakeSportsDataProvider(SportsTestData data) : ISportsDataProvider
    {
        public bool IsConfigured => data.Configured;

        public Task<SportsDataSnapshot> GetSnapshotAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        {
            data.SnapshotCalls++;
            data.LastFromUtc = fromUtc;
            data.LastToUtc = toUtc;
            var competitions = new List<ExternalCompetition>
            {
                new("test:comp", "Premier League", "PL", "England", "Europe", null)
            };
            var teams = new List<ExternalTeam>
            {
                new("test:home", "Liverpool FC", "Liverpool", null, "England"),
                new("test:away", "Manchester United FC", "Man United", null, "England")
            };
            var fixtures = new List<ExternalFixture>
            {
                new(
                    "test:fixture", "test:comp", "test:home", "test:away", data.Kickoff,
                    data.Live ? FixtureStatus.Live : FixtureStatus.Scheduled,
                    data.Live ? 1 : null, data.Live ? 0 : null)
            };
            if (data.ExtraKickoff is { } extra)
                fixtures.Add(new ExternalFixture(
                    "test:extra", "test:comp", "test:home", "test:away", extra,
                    FixtureStatus.Scheduled, null, null));
            if (data.SportEvent)
            {
                competitions.Add(new ExternalCompetition(
                    "test:golf", "European Tour", null, "International", "International", null, "Golf"));
                fixtures.Add(new ExternalFixture(
                    "test:golf-round", "test:golf", null, null, data.Kickoff,
                    FixtureStatus.Scheduled, null, null,
                    "Capital.com Australian Open Round 2", "Kingston Heath Golf Club"));
            }
            if (data.DartsEvent)
            {
                competitions.Add(new ExternalCompetition(
                    "test:darts", "PDC Darts", null, "England", "Europe", null, "Darts"));
                fixtures.Add(new ExternalFixture(
                    "test:darts-event", "test:darts", null, null, data.Kickoff.Date,
                    FixtureStatus.Scheduled, null, null,
                    "Paddy Power World Darts Championship Round 3 Day 1", "Alexandra Palace",
                    HasExactStartTime: false,
                    Sessions:
                    [
                        new ExternalFixtureSession("Afternoon Session", data.Kickoff.Date.AddHours(12).AddMinutes(30), data.Kickoff.Date.AddHours(19)),
                        new ExternalFixtureSession("Evening Session", data.Kickoff.Date.AddHours(19), null)
                    ]));
            }

            return Task.FromResult(new SportsDataSnapshot(competitions, teams, fixtures));
        }
    }

    private sealed class FakeEpgCatalog(SignalDbContext db, SportsTestData data) : IProviderEpgCatalog
    {
        public async Task<IReadOnlyList<ChannelProgramme>> GetSportsProgrammesAsync(
            DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        {
            var channels = await db.Channels.ToListAsync(cancellationToken);
            var programme = data.DartsEvent
                ? new EpgProgram(
                    "sports.f1",
                    "PDC World Darts Championship : Day 14",
                    "Live darts coverage",
                    new DateTimeOffset(data.Kickoff.Date.AddHours(12).AddMinutes(30), TimeSpan.Zero),
                    new DateTimeOffset(data.Kickoff.Date.AddHours(16).AddMinutes(30), TimeSpan.Zero),
                    false)
                : new EpgProgram(
                    "sports.uk",
                    "Premier League: Liverpool vs Manchester United",
                    "Live football coverage",
                    new DateTimeOffset(data.Kickoff, TimeSpan.Zero),
                    new DateTimeOffset(data.Kickoff.AddHours(2), TimeSpan.Zero),
                    false);
            return channels.Select(channel => new ChannelProgramme(channel, programme)).ToArray();
        }
    }

    private sealed class SportsApiFactory(
        bool live = false,
        bool configured = true,
        DateTime? extraKickoff = null,
        bool sportEvent = false,
        bool dartsEvent = false,
        bool authenticationEnabled = false) : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"signal-sports-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = authenticationEnabled.ToString(),
                ["Authentication:LocalRegistrationEnabled"] = authenticationEnabled.ToString(),
                ["Sports:BackgroundSyncEnabled"] = "false"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SignalDbContext>();
                services.RemoveAll<DbContextOptions<SignalDbContext>>();
                services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
                services.RemoveAll<IHostedService>();
                services.RemoveAll<ISportsDataProvider>();
                services.RemoveAll<IProviderEpgCatalog>();
                services.AddSingleton(new SportsTestData { Live = live, Configured = configured, ExtraKickoff = extraKickoff, SportEvent = sportEvent, DartsEvent = dartsEvent });
                services.AddSingleton<ISportsDataProvider, FakeSportsDataProvider>();
                services.AddScoped<IProviderEpgCatalog, FakeEpgCatalog>();
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Cleanup();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Cleanup();
        }

        private void Cleanup()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(DatabasePath + suffix)) File.Delete(DatabasePath + suffix);
            var keys = Path.Combine(Path.GetDirectoryName(DatabasePath)!, Path.GetFileNameWithoutExtension(DatabasePath) + "-keys");
            if (Directory.Exists(keys))
            {
                foreach (var file in Directory.GetFiles(keys, "*", SearchOption.TopDirectoryOnly)) File.Delete(file);
                Directory.Delete(keys);
            }
        }
    }
}
