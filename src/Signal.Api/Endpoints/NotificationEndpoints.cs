using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signal.Api.Data;
using Signal.Api.Models.Notifications;
using Signal.Api.Services.Authentication;
using Signal.Api.Services.Notifications;

namespace Signal.Api.Endpoints;

public static class NotificationEndpoints
{
    public static RouteGroupBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints, bool authenticationEnabled)
    {
        var group = endpoints.MapGroup("/api/v1/notifications").WithTags("Notifications");
        if (authenticationEnabled) group.RequireAuthorization();

        group.MapGet("", async (
            int? page, int? pageSize, bool? unreadOnly, HttpContext context,
            SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 20, 1, 100);
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);

            var query = db.Notifications.AsNoTracking()
                .Where(item => item.UserId == userId && item.DeletedAtUtc == null);
            if (unreadOnly == true) query = query.Where(item => item.ReadAtUtc == null);

            var totalCount = await query.CountAsync(cancellationToken);
            var unreadCount = await db.Notifications.AsNoTracking()
                .CountAsync(item => item.UserId == userId && item.DeletedAtUtc == null && item.ReadAtUtc == null, cancellationToken);
            var items = await query
                .OrderByDescending(item => item.CreatedAtUtc)
                .Skip((pageNumber - 1) * limit)
                .Take(limit)
                .Select(item => new NotificationSummary(item.Id, item.Type, item.Title, item.Message, item.CreatedAtUtc, item.ReadAtUtc, item.RelatedEntityType, item.RelatedEntityId, item.ActionUrl))
                .ToListAsync(cancellationToken);

            return Results.Ok(new NotificationPage(items, totalCount, unreadCount, pageNumber, limit));
        });

        group.MapGet("/unread-count", async (HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var count = await db.Notifications.AsNoTracking()
                .CountAsync(item => item.UserId == userId && item.DeletedAtUtc == null && item.ReadAtUtc == null, cancellationToken);
            return Results.Ok(new { count });
        });

        group.MapPost("/{id:int}/read", async (int id, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var notification = await db.Notifications.SingleOrDefaultAsync(
                item => item.Id == id && item.UserId == userId && item.DeletedAtUtc == null, cancellationToken);
            if (notification is null) return Results.NotFound();
            notification.ReadAtUtc ??= DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { notification.Id, notification.ReadAtUtc });
        });

        group.MapPost("/read-all", async (HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var now = DateTime.UtcNow;
            var unread = await db.Notifications
                .Where(item => item.UserId == userId && item.DeletedAtUtc == null && item.ReadAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var notification in unread) notification.ReadAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { count = unread.Count });
        });

        group.MapDelete("/{id:int}", async (int id, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var notification = await db.Notifications.SingleOrDefaultAsync(
                item => item.Id == id && item.UserId == userId && item.DeletedAtUtc == null, cancellationToken);
            if (notification is null) return Results.NotFound();
            notification.DeletedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        group.MapGet("/subscriptions", async (HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var subscriptions = await db.NotificationSubscriptions.AsNoTracking()
                .Where(item => item.UserId == userId)
                .OrderBy(item => item.CreatedAtUtc)
                .Select(item => new NotificationSubscriptionSummary(item.Type, item.EntityId, item.CreatedAtUtc))
                .ToListAsync(cancellationToken);
            return Results.Ok(subscriptions);
        });

        group.MapPost("/subscriptions", async (
            NotificationSubscriptionRequest request, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            if (!NotificationType.IsKnown(request.Type))
                return Results.Problem($"Unknown notification type '{request.Type}'.", statusCode: StatusCodes.Status422UnprocessableEntity);
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var exists = await db.NotificationSubscriptions.AnyAsync(
                item => item.UserId == userId && item.Type == request.Type && item.EntityId == request.EntityId, cancellationToken);
            if (!exists)
            {
                db.NotificationSubscriptions.Add(new NotificationSubscription
                {
                    UserId = userId,
                    Type = request.Type,
                    EntityId = request.EntityId,
                    CreatedAtUtc = DateTime.UtcNow
                });
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.Ok(new { request.Type, request.EntityId, subscribed = true });
        });

        group.MapDelete("/subscriptions/{type}/{entityId:int}", async (
            string type, int entityId, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var subscription = await db.NotificationSubscriptions.SingleOrDefaultAsync(
                item => item.UserId == userId && item.Type == type && item.EntityId == entityId, cancellationToken);
            if (subscription is null) return Results.NotFound();
            db.NotificationSubscriptions.Remove(subscription);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        var push = endpoints.MapGroup("/api/v1/push").WithTags("Notifications");
        if (authenticationEnabled) push.RequireAuthorization();

        push.MapGet("/vapid-public-key", (Microsoft.Extensions.Options.IOptions<Services.Notifications.NotificationOptions> options) =>
            Results.Ok(new { publicKey = string.IsNullOrWhiteSpace(options.Value.VapidPublicKey) ? null : options.Value.VapidPublicKey }));

        push.MapPost("/subscriptions", async (
            PushSubscriptionRequest request, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Endpoint))
                return Results.Problem("A push subscription endpoint is required.", statusCode: StatusCodes.Status422UnprocessableEntity);
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var existing = await db.PushSubscriptions.SingleOrDefaultAsync(
                item => item.UserId == userId && item.Endpoint == request.Endpoint, cancellationToken);
            if (existing is null)
            {
                db.PushSubscriptions.Add(new PushSubscription
                {
                    UserId = userId,
                    Endpoint = request.Endpoint,
                    P256dh = request.P256dh ?? "",
                    Auth = request.Auth ?? "",
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
            else
            {
                existing.P256dh = request.P256dh ?? existing.P256dh;
                existing.Auth = request.Auth ?? existing.Auth;
                existing.LastUsedAtUtc = DateTime.UtcNow;
            }
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { subscribed = true });
        });

        push.MapDelete("/subscriptions", async (
            string? endpoint, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(endpoint))
                return Results.Problem("A push subscription endpoint is required.", statusCode: StatusCodes.Status422UnprocessableEntity);
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var existing = await db.PushSubscriptions.SingleOrDefaultAsync(
                item => item.UserId == userId && item.Endpoint == endpoint, cancellationToken);
            if (existing is null) return Results.NotFound();
            db.PushSubscriptions.Remove(existing);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        push.MapPost("/test", async (
            HttpContext context, SignalDbContext db, IPushNotificationService pushService, CancellationToken cancellationToken) =>
        {
            var userId = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var subscriptions = await db.PushSubscriptions
                .Where(item => item.UserId == userId)
                .ToListAsync(cancellationToken);
            if (subscriptions.Count == 0)
                return Results.Problem("This device has no push subscription yet. Enable notifications first.", statusCode: StatusCodes.Status422UnprocessableEntity);
            if (!pushService.IsConfigured)
                return Results.Problem("The server has no VAPID key configured, so push delivery is disabled.", statusCode: StatusCodes.Status422UnprocessableEntity);

            var payload = JsonSerializer.Serialize(new
            {
                title = "Signal test notification",
                message = "Push delivery is working. Match and programme alerts will arrive here.",
                tag = "signal-test",
                url = "/",
            });

            // History is persisted regardless of the delivery outcome, so the test
            // always lands in the bell even when push delivery fails.
            db.Notifications.Add(new Notification
            {
                UserId = userId,
                Type = NotificationType.Test,
                Title = "Signal test notification",
                Message = "Push delivery is working. Match and programme alerts will arrive here.",
                CreatedAtUtc = DateTime.UtcNow,
                ActionUrl = "/"
            });

            var sent = 0;
            var expired = 0;
            var failed = 0;
            foreach (var subscription in subscriptions)
            {
                var result = await pushService.SendAsync(subscription, payload, cancellationToken);
                if (result == PushDeliveryResult.Sent) sent++;
                else if (result == PushDeliveryResult.Expired)
                {
                    expired++;
                    db.PushSubscriptions.Remove(subscription);
                }
                else failed++;
            }
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { sent, expired, failed, total = subscriptions.Count });
        });

        return group;
    }
}