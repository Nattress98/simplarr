using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Models.Notifications;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Providers;

namespace Signal.Api.Services.Notifications;

/// <summary>
/// Creates notification history rows and attempts Web Push delivery when
/// subscribed events start: followed-team match kick-offs, individual fixture
/// starts and EPG programmes going on air. Runs on a fixed interval so it
/// survives restarts and never depends on a browser being open.
/// </summary>
public sealed class NotificationSchedulerBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationOptions> options,
    ILogger<NotificationSchedulerBackgroundService> logger) : BackgroundService
{
    /// <summary>Fixtures that started within this window are still announced.</summary>
    private const int StartLookbackMinutes = 30;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.BackgroundSchedulerEnabled)
        {
            logger.LogInformation("Notification background scheduler is disabled.");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            // Give the host time to finish startup before the first pass.
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Notification scheduling failed; it will retry on the next interval.");
            }
        }
        while (await WaitForNextTickAsync(timer, stoppingToken));
    }

    /// <summary>One scheduling pass. Public so tests can drive it directly.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        var push = scope.ServiceProvider.GetRequiredService<IPushNotificationService>();
        var epg = scope.ServiceProvider.GetRequiredService<IChannelEpgService>();
        var now = DateTime.UtcNow;
        var startedAfter = now.AddMinutes(-StartLookbackMinutes);

        var subscriptions = await db.NotificationSubscriptions.AsNoTracking().ToListAsync(cancellationToken);
        if (subscriptions.Count == 0) return;

        var fired = new List<Notification>();
        var oneShotSubscriptionIds = new List<int>();

        foreach (var firedEntry in await RunFixtureSubscriptionsAsync(db, subscriptions, now, startedAfter, cancellationToken))
        {
            if (firedEntry.Notification is not null) fired.Add(firedEntry.Notification);
            oneShotSubscriptionIds.AddRange(firedEntry.RemovedSubscriptionIds);
        }

        foreach (var firedEntry in await RunEpgSubscriptionsAsync(db, subscriptions, epg, now, cancellationToken))
        {
            if (firedEntry.Notification is not null) fired.Add(firedEntry.Notification);
            oneShotSubscriptionIds.AddRange(firedEntry.RemovedSubscriptionIds);
        }

        if (fired.Count > 0)
        {
            db.Notifications.AddRange(fired);
            if (oneShotSubscriptionIds.Count > 0)
                db.NotificationSubscriptions.RemoveRange(
                    await db.NotificationSubscriptions
                        .Where(subscription => oneShotSubscriptionIds.Contains(subscription.Id))
                        .ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);

            await DeliverAsync(db, push, fired, now, cancellationToken);
        }
    }

    private async Task<List<FiredNotification>> RunFixtureSubscriptionsAsync(
        SignalDbContext db, IReadOnlyList<NotificationSubscription> subscriptions, DateTime nowUtc, DateTime startedAfter, CancellationToken cancellationToken)
    {
        var results = new List<FiredNotification>();
        var fixtureSubscriptions = subscriptions
            .Where(subscription => subscription.Type is NotificationType.TeamMatchStart or NotificationType.SportsEventStart)
            .ToArray();
        if (fixtureSubscriptions.Length == 0) return results;

        var fixtures = await db.Fixtures.AsNoTracking()
            .Include(fixture => fixture.Competition)
            .Include(fixture => fixture.HomeTeam)
            .Include(fixture => fixture.AwayTeam)
            .Where(fixture => fixture.Status == FixtureStatus.Scheduled && fixture.ScheduledAtUtc <= nowUtc && fixture.ScheduledAtUtc > startedAfter)
            .ToListAsync(cancellationToken);

        foreach (var subscription in fixtureSubscriptions)
        {
            var fixture = fixtures.FirstOrDefault(item =>
                subscription.Type == NotificationType.TeamMatchStart
                    ? item.HomeTeamId == subscription.EntityId || item.AwayTeamId == subscription.EntityId
                    : item.Id == subscription.EntityId);
            if (fixture is null) continue;

            // Team subscriptions are durable, so the same fixture must never be
            // announced twice across scheduler runs. One-shot subscriptions are
            // removed after firing instead, which also prevents duplicates.
            if (subscription.Type == NotificationType.TeamMatchStart &&
                await db.Notifications.AnyAsync(item =>
                    item.UserId == subscription.UserId &&
                    item.RelatedEntityType == "Fixture" &&
                    item.RelatedEntityId == fixture.Id, cancellationToken))
                continue;

            // Team subscriptions are durable and rely on the history check above
            // for de-duplication. Fixture subscriptions are one-shot: they are
            // removed after firing so they never announce the same match twice.
            var removedSubscriptionIds = subscription.Type == NotificationType.SportsEventStart
                ? new[] { subscription.Id }
                : Array.Empty<int>();
            results.Add(new FiredNotification(BuildFixtureNotification(subscription, fixture), removedSubscriptionIds));
        }

        return results;
    }

    private async Task<List<FiredNotification>> RunEpgSubscriptionsAsync(
        SignalDbContext db, IReadOnlyList<NotificationSubscription> subscriptions, IChannelEpgService epg, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var results = new List<FiredNotification>();
        var epgSubscriptions = subscriptions
            .Where(subscription => subscription.Type == NotificationType.EpgEventStart)
            .ToArray();
        if (epgSubscriptions.Length == 0) return results;

        var channelIds = epgSubscriptions.Select(subscription => subscription.EntityId).Distinct().ToArray();
        var channels = await db.Channels.AsNoTracking()
            .Where(channel => channelIds.Contains(channel.Id))
            .ToListAsync(cancellationToken);

        var nowOffset = new DateTimeOffset(nowUtc, TimeSpan.Zero);
        foreach (var subscription in epgSubscriptions)
        {
            var channel = channels.FirstOrDefault(item => item.Id == subscription.EntityId);
            // The channel no longer exists: drop the stale subscription.
            if (channel is null)
            {
                results.Add(new FiredNotification(null, [subscription.Id]));
                continue;
            }

            IReadOnlyList<EpgProgram> programmes;
            try
            {
                programmes = await epg.GetChannelProgrammesAsync(channel.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException or UriFormatException or System.Xml.XmlException)
            {
                logger.LogDebug(exception, "EPG lookup for channel {ChannelId} failed.", channel.Id);
                continue;
            }

            // Fire when the subscribed programme is on air. The subscription
            // must predate the programme start so subscribing to a future
            // programme does not fire immediately for whatever is on now.
            var onAir = programmes.FirstOrDefault(programme =>
                programme.StartUtc <= nowOffset &&
                programme.StopUtc > nowOffset &&
                programme.StartUtc >= new DateTimeOffset(subscription.CreatedAtUtc.AddMinutes(-1), TimeSpan.Zero));
            if (onAir is null) continue;

            results.Add(new FiredNotification(BuildEpgNotification(subscription, channel, onAir), [subscription.Id]));
        }

        return results;
    }

    private async Task DeliverAsync(
        SignalDbContext db, IPushNotificationService push, List<Notification> notifications, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!push.IsConfigured) return;
        var userIds = notifications.Select(notification => notification.UserId).Distinct().ToArray();
        var pushSubscriptions = await db.PushSubscriptions
            .Where(subscription => userIds.Contains(subscription.UserId))
            .ToListAsync(cancellationToken);
        if (pushSubscriptions.Count == 0) return;

        var expiredIds = new List<int>();
        foreach (var group in notifications.GroupBy(notification => notification.UserId))
        {
            foreach (var notification in group)
            {
                var payload = JsonSerializer.Serialize(new
                {
                    title = notification.Title,
                    message = notification.Message,
                    url = notification.ActionUrl,
                    tag = $"signal:{notification.Type}:{notification.RelatedEntityId}"
                });
                foreach (var pushSubscription in pushSubscriptions.Where(item => item.UserId == notification.UserId))
                {
                    var result = await push.SendAsync(pushSubscription, payload, cancellationToken);
                    if (result == PushDeliveryResult.Expired) expiredIds.Add(pushSubscription.Id);
                    else if (result == PushDeliveryResult.Sent) pushSubscription.LastUsedAtUtc = nowUtc;
                }
            }
        }

        if (expiredIds.Count > 0)
            db.PushSubscriptions.RemoveRange(db.PushSubscriptions.Where(subscription => expiredIds.Contains(subscription.Id)));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static Notification BuildFixtureNotification(NotificationSubscription subscription, Fixture fixture)
    {
        var isTeamMatch = subscription.Type == NotificationType.TeamMatchStart;
        var matchup = fixture.HomeTeam is not null && fixture.AwayTeam is not null
            ? $"{fixture.HomeTeam.Name} vs {fixture.AwayTeam.Name}"
            : fixture.Name;
        return new Notification
        {
            UserId = subscription.UserId,
            Type = subscription.Type,
            Title = matchup ?? (isTeamMatch ? "Match start" : "Event start"),
            Message = isTeamMatch
                ? $"{fixture.Competition?.Name ?? "The match"} kicks off now."
                : "The event is starting now.",
            CreatedAtUtc = DateTime.UtcNow,
            RelatedEntityType = "Fixture",
            RelatedEntityId = fixture.Id,
            ActionUrl = "/sports"
        };
    }

    private static Notification BuildEpgNotification(NotificationSubscription subscription, LiveChannel channel, EpgProgram programme) => new()
    {
        UserId = subscription.UserId,
        Type = NotificationType.EpgEventStart,
        Title = programme.Title,
        Message = $"Now on {channel.Name}.",
        CreatedAtUtc = DateTime.UtcNow,
        RelatedEntityType = "Channel",
        RelatedEntityId = channel.Id,
        ActionUrl = $"/live?channel={channel.Id}"
    };

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private sealed record FiredNotification(Notification? Notification, IReadOnlyList<int> RemovedSubscriptionIds);
}