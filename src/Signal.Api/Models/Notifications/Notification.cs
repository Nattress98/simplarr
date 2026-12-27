namespace Signal.Api.Models.Notifications;

/// <summary>
/// A notification in a user's history. History rows are persisted independently
/// of push delivery, so a failed or skipped push never hides a notification.
/// </summary>
public sealed class Notification
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Type { get; set; } = NotificationType.TeamMatchStart;
    public string Title { get; set; } = "";
    public string? Message { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Null while unread; set when the user opens or dismisses it.</summary>
    public DateTime? ReadAtUtc { get; set; }
    /// <summary>Soft delete keeps history rows out of the list without losing ids.</summary>
    public DateTime? DeletedAtUtc { get; set; }
    public string? RelatedEntityType { get; set; }
    public int? RelatedEntityId { get; set; }
    /// <summary>Frontend route opened when the notification is clicked.</summary>
    public string? ActionUrl { get; set; }
}

/// <summary>Notification categories used by the scheduler and the bell UI.</summary>
public static class NotificationType
{
    public const string TeamMatchStart = "TeamMatchStart";
    public const string SportsEventStart = "SportsEventStart";
    public const string EpgEventStart = "EpgEventStart";
    /// <summary>Synthetic category for the "Send test notification" button; never bell-subscribed.</summary>
    public const string Test = "Test";

    public static bool IsKnown(string type) => type is TeamMatchStart or SportsEventStart or EpgEventStart;
}

/// <summary>
/// A browser push subscription (Web Push endpoint plus its encryption keys).
/// One user can register several devices; expired endpoints are pruned when
/// the push service reports them as gone.
/// </summary>
public sealed class PushSubscription
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
}

/// <summary>
/// A user's bell subscription: "notify me when this entity starts". Team
/// subscriptions are durable (every future match for the team fires); fixture
/// and EPG subscriptions are removed once they have fired.
/// </summary>
public sealed class NotificationSubscription
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Type { get; set; } = "";
    public int EntityId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Notification representation returned by the API.</summary>
public sealed record NotificationSummary(
    int Id,
    string Type,
    string Title,
    string? Message,
    DateTime CreatedAtUtc,
    DateTime? ReadAtUtc,
    string? RelatedEntityType,
    int? RelatedEntityId,
    string? ActionUrl);

/// <summary>Page of notifications plus the unread count used by the nav badge.</summary>
public sealed record NotificationPage(
    IReadOnlyList<NotificationSummary> Items,
    int TotalCount,
    int UnreadCount,
    int Page,
    int PageSize);

public sealed record NotificationSubscriptionSummary(string Type, int EntityId, DateTime CreatedAtUtc);

public sealed record NotificationSubscriptionRequest(string Type, int EntityId);

public sealed record PushSubscriptionRequest(string Endpoint, string? P256dh, string? Auth);