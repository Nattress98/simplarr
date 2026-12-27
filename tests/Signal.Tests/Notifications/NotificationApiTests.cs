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
using Signal.Api.Models.Notifications;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Notifications;
using Signal.Api.Services.Providers;

namespace Signal.Tests.Notifications;

public sealed class NotificationApiTests
{
    [Fact]
    public async Task PushSubscriptionRegistrationIsIdempotentAndRemovable()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();

        var publicKey = await client.GetFromJsonAsync<JsonElement>("/api/v1/push/vapid-public-key");
        Assert.Equal("test-public-key", publicKey.GetProperty("publicKey").GetString());

        var body = new PushSubscriptionRequest("https://push.example.test/endpoint-1", "p256dh-key", "auth-secret");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/push/subscriptions", body)).StatusCode);
        // Re-registering the same endpoint updates the keys instead of adding a row.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/push/subscriptions", body with { P256dh = "rotated" })).StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var subscription = await db.PushSubscriptions.SingleAsync();
            Assert.Equal("shared", subscription.UserId);
            Assert.Equal("https://push.example.test/endpoint-1", subscription.Endpoint);
            Assert.Equal("rotated", subscription.P256dh);
        }

        var removeUrl = $"/api/v1/push/subscriptions?endpoint={Uri.EscapeDataString(body.Endpoint)}";
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(removeUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(removeUrl)).StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            Assert.Empty(await db.PushSubscriptions.ToListAsync());
        }
    }

    [Fact]
    public async Task PushTestEndpointDeliversToEverySubscriptionAndPrunesExpiredOnes()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();

        // Without a subscription there is nothing to deliver to.
        var empty = await client.PostAsync("/api/v1/push/test", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);

        foreach (var endpoint in new[] { "https://push.example.test/device-1", "https://push.example.test/device-2" })
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/push/subscriptions",
                new PushSubscriptionRequest(endpoint, "p256dh-key", "auth-secret"))).StatusCode);

        var fake = factory.Services.GetRequiredService<FakePushNotificationService>();
        fake.Result = subscription => subscription.Endpoint.EndsWith("device-2")
            ? PushDeliveryResult.Expired
            : PushDeliveryResult.Sent;

        var response = await client.PostAsync("/api/v1/push/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, result.GetProperty("total").GetInt32());
        Assert.Equal(1, result.GetProperty("sent").GetInt32());
        Assert.Equal(1, result.GetProperty("expired").GetInt32());
        Assert.Contains("Signal test notification", fake.Sends[0].Payload);

        // The expired endpoint is pruned so future pushes do not retry it, and
        // the test itself is persisted to history regardless of delivery.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var item = Assert.Single(await db.PushSubscriptions.ToListAsync());
            Assert.Equal("https://push.example.test/device-1", item.Endpoint);

            var notification = Assert.Single(await db.Notifications.ToListAsync());
            Assert.Equal(NotificationType.Test, notification.Type);
            Assert.Equal("Signal test notification", notification.Title);
        }
    }

    [Fact]
    public async Task EventSubscriptionsPreventDuplicatesAndCanBeRemoved()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();

        var request = new NotificationSubscriptionRequest(NotificationType.TeamMatchStart, 7);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/notifications/subscriptions", request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/notifications/subscriptions", request)).StatusCode);

        var subscriptions = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/notifications/subscriptions");
        var item = Assert.Single(subscriptions!);
        Assert.Equal(NotificationType.TeamMatchStart, item.GetProperty("type").GetString());
        Assert.Equal(7, item.GetProperty("entityId").GetInt32());

        // Unknown types are rejected.
        var unknown = await client.PostAsJsonAsync("/api/v1/notifications/subscriptions", new NotificationSubscriptionRequest("Nope", 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/v1/notifications/subscriptions/TeamMatchStart/7")).StatusCode);
        var remainingSubscriptions = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/notifications/subscriptions");
        Assert.Empty(remainingSubscriptions ?? []);
    }

    [Fact]
    public async Task HistoryIsPagedAndReadStateIsTracked()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();
        await SeedNotificationsAsync(factory, count: 3);

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, page.GetProperty("unreadCount").GetInt32()); // only the oldest seeded row is read
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, items.Length);
        // Newest first.
        Assert.True(items[0].GetProperty("createdAtUtc").GetDateTime() >= items[2].GetProperty("createdAtUtc").GetDateTime());

        var firstId = items[2].GetProperty("id").GetInt32(); // oldest, already read
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/notifications/{firstId}/read", null)).StatusCode);

        var unreadOnly = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications?unreadOnly=true");
        Assert.Equal(2, unreadOnly.GetProperty("totalCount").GetInt32());

        var paged = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications?page=2&pageSize=2");
        Assert.Equal(1, paged.GetProperty("items").GetArrayLength());

        var readAll = await client.PostAsync("/api/v1/notifications/read-all", null);
        Assert.Equal(HttpStatusCode.OK, readAll.StatusCode);
        var unreadCount = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications/unread-count");
        Assert.Equal(0, unreadCount.GetProperty("count").GetInt32());

        var deletedId = items[0].GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/notifications/{deletedId}")).StatusCode);
        var afterDelete = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(2, afterDelete.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/v1/notifications/{deletedId}")).StatusCode);
    }

    [Fact]
    public async Task SchedulerAnnouncesTeamMatchesAndRemovesOneShotSubscriptions()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();
        var (competitionId, homeTeamId, awayTeamId, fixtureId) = await SeedSportsAsync(factory);

        using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            db.NotificationSubscriptions.AddRange(
                new NotificationSubscription { UserId = "shared", Type = NotificationType.TeamMatchStart, EntityId = homeTeamId, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5) },
                new NotificationSubscription { UserId = "shared", Type = NotificationType.SportsEventStart, EntityId = fixtureId, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5) });
            db.PushSubscriptions.Add(new PushSubscription
            {
                UserId = "shared",
                Endpoint = "https://push.example.test/device-1",
                P256dh = "p256dh",
                Auth = "auth",
                CreatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var push = factory.Services.GetRequiredService<FakePushNotificationService>();
        var scheduler = factory.Services.GetRequiredService<NotificationSchedulerBackgroundService>();
        await scheduler.RunOnceAsync();

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        var notifications = page.GetProperty("items").EnumerateArray().ToArray();
        var teamNotification = notifications.Single(item => item.GetProperty("type").GetString() == NotificationType.TeamMatchStart);
        Assert.Equal("Home United vs Away City", teamNotification.GetProperty("title").GetString());
        Assert.Equal("/sports", teamNotification.GetProperty("actionUrl").GetString());
        var eventNotification = notifications.Single(item => item.GetProperty("type").GetString() == NotificationType.SportsEventStart);
        Assert.Equal("Home United vs Away City", eventNotification.GetProperty("title").GetString());

        // Both notifications were pushed to the registered device.
        Assert.Equal(2, push.Sends.Count);
        Assert.All(push.Sends, send =>
        {
            Assert.Equal("https://push.example.test/device-1", send.Subscription.Endpoint);
            Assert.Contains("\"url\":\"/sports\"", send.Payload);
        });

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            // One-shot fixture subscription is consumed; the team subscription is durable.
            var remaining = await db.NotificationSubscriptions.ToListAsync();
            var oneShot = Assert.Single(remaining);
            Assert.Equal(NotificationType.TeamMatchStart, oneShot.Type);
            Assert.Equal(homeTeamId, oneShot.EntityId);
        }

        // A second run must not duplicate the team-match notification.
        await scheduler.RunOnceAsync();
        var again = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(2, again.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, push.Sends.Count);
    }

    [Fact]
    public async Task SchedulerKeepsHistoryWhenPushFailsOrExpires()
    {
        await using var factory = new NotificationApiFactory();
        var (_, homeTeamId, _, fixtureId) = await SeedSportsAsync(factory);

        using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            db.NotificationSubscriptions.Add(new NotificationSubscription
            {
                UserId = "shared",
                Type = NotificationType.TeamMatchStart,
                EntityId = homeTeamId,
                CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5)
            });
            db.PushSubscriptions.Add(new PushSubscription { UserId = "shared", Endpoint = "https://push.example.test/gone", P256dh = "p", Auth = "a", CreatedAtUtc = DateTime.UtcNow });
            db.PushSubscriptions.Add(new PushSubscription { UserId = "shared", Endpoint = "https://push.example.test/flaky", P256dh = "p", Auth = "a", CreatedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var push = factory.Services.GetRequiredService<FakePushNotificationService>();
        push.Result = subscription => subscription.Endpoint.EndsWith("/gone", StringComparison.Ordinal) ? PushDeliveryResult.Expired : PushDeliveryResult.Failed;

        var scheduler = factory.Services.GetRequiredService<NotificationSchedulerBackgroundService>();
        await scheduler.RunOnceAsync();

        // History is independent of push success.
        var page = await clientPageAsync(factory);
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());

        await using var verify = factory.Services.CreateAsyncScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<SignalDbContext>();
        // The expired endpoint was pruned; the failing one stays for a retry.
        var remaining = await verifyDb.PushSubscriptions.ToListAsync();
        var kept = Assert.Single(remaining);
        Assert.Equal("https://push.example.test/flaky", kept.Endpoint);
    }

    [Fact]
    public async Task EpgSubscriptionNotifiesWhenProgrammeIsOnAir()
    {
        await using var factory = new NotificationApiFactory();
        using var client = factory.CreateClient();
        var channelId = await SeedChannelAsync(factory);

        using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            db.NotificationSubscriptions.Add(new NotificationSubscription
            {
                UserId = "shared",
                Type = NotificationType.EpgEventStart,
                EntityId = channelId,
                CreatedAtUtc = DateTime.UtcNow.AddMinutes(-10)
            });
            await db.SaveChangesAsync();
        }

        var epg = factory.Services.GetRequiredService<FakeChannelEpgService>();
        var now = DateTimeOffset.UtcNow;
        epg.Programmes[channelId] =
        [
            new EpgProgram("epg.1", "Already Started", null, now.AddMinutes(-40), now.AddMinutes(-5), false),
            new EpgProgram("epg.1", "Tonight's Programme", null, now.AddMinutes(-5), now.AddHours(1), false)
        ];

        var scheduler = factory.Services.GetRequiredService<NotificationSchedulerBackgroundService>();
        await scheduler.RunOnceAsync();

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        var notification = page.GetProperty("items")[0];
        Assert.Equal("Tonight's Programme", notification.GetProperty("title").GetString());
        Assert.Equal(NotificationType.EpgEventStart, notification.GetProperty("type").GetString());
        Assert.Equal($"/live?channel={channelId}", notification.GetProperty("actionUrl").GetString());

        await using var scope2 = factory.Services.CreateAsyncScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<SignalDbContext>();
        // One-shot subscription is consumed after firing.
        Assert.Empty(await db2.NotificationSubscriptions.ToListAsync());
    }

    [Fact]
    public async Task NotificationsAreIsolatedPerUserWhenAuthenticationIsEnabled()
    {
        await using var factory = new NotificationApiFactory(authenticationEnabled: true);
        using var admin = factory.CreateClient();
        var registration = await admin.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var adminId = (await registration.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        await SignInAsync(admin, "admin@example.test", "Admin!Password123");

        using var user = factory.CreateClient();
        var userRegistration = await user.PostAsJsonAsync("/api/v1/auth/register", new { email = "user@example.test", password = "User!Password123" });
        Assert.Equal(HttpStatusCode.Created, userRegistration.StatusCode);
        await SignInAsync(user, "user@example.test", "User!Password123");

        await SeedNotificationsAsync(factory, userId: adminId, count: 1);

        var adminPage = await admin.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(1, adminPage.GetProperty("totalCount").GetInt32());
        var userPage = await user.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(0, userPage.GetProperty("totalCount").GetInt32());
    }

    private static async Task<JsonElement> clientPageAsync(NotificationApiFactory factory)
    {
        using var client = factory.CreateClient();
        return await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static async Task<(int CompetitionId, int HomeTeamId, int AwayTeamId, int FixtureId)> SeedSportsAsync(NotificationApiFactory factory)
    {
        using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        var competition = new Competition { ExternalId = "test:comp", Name = "Premier League", Sport = "Soccer" };
        var home = new Team { ExternalId = "test:home", Name = "Home United" };
        var away = new Team { ExternalId = "test:away", Name = "Away City" };
        db.Competitions.Add(competition);
        db.Teams.Add(home);
        db.Teams.Add(away);
        await db.SaveChangesAsync();
        var fixture = new Fixture
        {
            ExternalId = "test:fixture",
            CompetitionId = competition.Id,
            HomeTeamId = home.Id,
            AwayTeamId = away.Id,
            // Kick-off just happened; the scheduler announces it on the next pass.
            ScheduledAtUtc = DateTime.UtcNow.AddMinutes(-1),
            Status = FixtureStatus.Scheduled
        };
        db.Fixtures.Add(fixture);
        await db.SaveChangesAsync();
        return (competition.Id, home.Id, away.Id, fixture.Id);
    }

    private static async Task<int> SeedChannelAsync(NotificationApiFactory factory)
    {
        using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        var provider = new IptvProvider
        {
            Name = "Test IPTV",
            Type = "m3u",
            ProtectedCredentials = "unused",
            CreatedAtUtc = DateTime.UtcNow
        };
        db.Providers.Add(provider);
        await db.SaveChangesAsync();
        var channel = new LiveChannel
        {
            ProviderId = provider.Id,
            SyncKey = "epg-test-channel",
            ExternalId = "epg-1",
            OriginalName = "Test Channel",
            Name = "Test Channel",
            EpgChannelId = "epg.1",
            SearchText = "test channel",
            ProtectedStreamUrl = "unused",
            IsAvailable = true
        };
        db.Channels.Add(channel);
        await db.SaveChangesAsync();
        return channel.Id;
    }

    private static async Task SeedNotificationsAsync(NotificationApiFactory factory, int count, string userId = "shared")
    {
        using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        for (var index = 0; index < count; index++)
        {
            db.Notifications.Add(new Notification
            {
                UserId = userId,
                Type = NotificationType.TeamMatchStart,
                Title = $"Notification {count - index}",
                CreatedAtUtc = DateTime.UtcNow.AddMinutes(-count + index),
                // Only the oldest seeded notification starts read; the rest are unread.
                ReadAtUtc = index == 0 ? DateTime.UtcNow : null
            });
        }
        await db.SaveChangesAsync();
    }

    private sealed class FakePushNotificationService : IPushNotificationService
    {
        public List<(PushSubscription Subscription, string Payload)> Sends { get; } = [];
        public Func<PushSubscription, PushDeliveryResult> Result { get; set; } = _ => PushDeliveryResult.Sent;

        public bool IsConfigured => true;

        public Task<PushDeliveryResult> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken = default)
        {
            Sends.Add((subscription, payloadJson));
            return Task.FromResult(Result(subscription));
        }
    }

    private sealed class FakeChannelEpgService : IChannelEpgService
    {
        public Dictionary<int, IReadOnlyList<EpgProgram>> Programmes { get; } = [];

        public Task<IReadOnlyList<EpgProgram>> GetChannelProgrammesAsync(int channelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Programmes.TryGetValue(channelId, out var programmes) ? programmes : (IReadOnlyList<EpgProgram>)[]);
    }

    private sealed class NotificationApiFactory(bool authenticationEnabled = false) : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"signal-notifications-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = authenticationEnabled.ToString(),
                ["Authentication:LocalRegistrationEnabled"] = authenticationEnabled.ToString(),
                ["Sports:BackgroundSyncEnabled"] = "false",
                ["Notifications:BackgroundSchedulerEnabled"] = "false",
                ["Notifications:VapidPublicKey"] = "test-public-key",
                ["Notifications:VapidPrivateKey"] = "test-private-key"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SignalDbContext>();
                services.RemoveAll<DbContextOptions<SignalDbContext>>();
                services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
                services.RemoveAll<IHostedService>();
                // The factory removes the hosted services so they do not run in
                // tests; the scheduler is re-registered as a plain singleton so
                // tests can drive RunOnceAsync directly.
                services.AddSingleton<NotificationSchedulerBackgroundService>();
                services.RemoveAll<IPushNotificationService>();
                services.AddSingleton<FakePushNotificationService>();
                services.AddSingleton<IPushNotificationService>(provider => provider.GetRequiredService<FakePushNotificationService>());
                services.RemoveAll<IChannelEpgService>();
                services.AddSingleton<FakeChannelEpgService>();
                services.AddScoped<IChannelEpgService>(provider => provider.GetRequiredService<FakeChannelEpgService>());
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