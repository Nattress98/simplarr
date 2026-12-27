using System.Net;
using Microsoft.Extensions.Options;
using Signal.Api.Models.Notifications;

namespace Signal.Api.Services.Notifications;

/// <summary>Outcome of a single push delivery attempt.</summary>
public enum PushDeliveryResult
{
    /// <summary>The push service accepted the message.</summary>
    Sent,
    /// <summary>The endpoint is gone (404/410): the subscription should be pruned.</summary>
    Expired,
    /// <summary>Transient failure; the subscription stays and the next run retries.</summary>
    Failed
}

public interface IPushNotificationService
{
    /// <summary>True when VAPID keys are configured and pushes can be sent.</summary>
    bool IsConfigured { get; }

    Task<PushDeliveryResult> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken = default);
}

/// <summary>
/// Delivers Web Push notifications directly with VAPID keys — no Firebase or
/// other external provider is involved.
/// </summary>
public sealed class PushNotificationService(IOptions<NotificationOptions> options, ILogger<PushNotificationService> logger) : IPushNotificationService
{
    private readonly WebPush.WebPushClient client = new();

    public bool IsConfigured
    {
        get
        {
            var settings = options.Value;
            return !string.IsNullOrWhiteSpace(settings.VapidPublicKey) && !string.IsNullOrWhiteSpace(settings.VapidPrivateKey);
        }
    }

    public async Task<PushDeliveryResult> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var vapidDetails = new WebPush.VapidDetails(settings.VapidSubject, settings.VapidPublicKey, settings.VapidPrivateKey);
        var pushSubscription = new WebPush.PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
        try
        {
            await client.SendNotificationAsync(pushSubscription, payloadJson, vapidDetails, cancellationToken);
            return PushDeliveryResult.Sent;
        }
        catch (WebPush.WebPushException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            // The push service no longer recognises the endpoint: the browser
            // unsubscribed or the subscription expired.
            return PushDeliveryResult.Expired;
        }
        catch (Exception exception) when (exception is WebPush.WebPushException or HttpRequestException)
        {
            logger.LogWarning(exception, "Web push delivery to {Endpoint} failed.", subscription.Endpoint);
            return PushDeliveryResult.Failed;
        }
    }
}