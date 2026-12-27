namespace Signal.Api.Services.Notifications;

public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>VAPID public key served to browsers so they can subscribe.</summary>
    public string VapidPublicKey { get; set; } = "";
    /// <summary>VAPID private key used to sign push requests.</summary>
    public string VapidPrivateKey { get; set; } = "";
    /// <summary>VAPID subject (contact) sent with every push request.</summary>
    public string VapidSubject { get; set; } = "mailto:notifications@signal.local";
    public bool BackgroundSchedulerEnabled { get; set; } = true;
}