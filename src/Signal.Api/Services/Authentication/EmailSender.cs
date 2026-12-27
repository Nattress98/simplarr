using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace Signal.Api.Services.Authentication;

public sealed class EmailOptions
{
    public const string SectionName = "Email";
    public bool Enabled { get; set; }
    public string PublicBaseUrl { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "Signal";
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

public interface IEmailSender
{
    Task SendAsync(string toAddress, string subject, string body, CancellationToken cancellationToken = default);
}

public sealed class SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string toAddress, string subject, string body, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.SmtpHost) || string.IsNullOrWhiteSpace(settings.FromAddress))
            throw new InvalidOperationException("Email delivery is not configured for this installation.");

        using var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress, string.IsNullOrWhiteSpace(settings.FromName) ? "Signal" : settings.FromName),
            Subject = subject,
            Body = body,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(toAddress));
        using var client = new SmtpClient(settings.SmtpHost, settings.SmtpPort)
        {
            EnableSsl = settings.UseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        if (!string.IsNullOrWhiteSpace(settings.Username))
            client.Credentials = new NetworkCredential(settings.Username, settings.Password);

#pragma warning disable CS0618 // SmtpClient has no built-in replacement in the shared framework.
        await client.SendMailAsync(message, cancellationToken);
#pragma warning restore CS0618
        logger.LogInformation("Sent email to {RecipientDomain} with subject {Subject}.", SafeDomain(toAddress), subject);
    }

    private static string SafeDomain(string address)
    {
        var at = address.LastIndexOf('@');
        return at >= 0 && at < address.Length - 1 ? address[(at + 1)..] : "unknown";
    }
}

public static class EmailConfiguration
{
    public static bool IsConfigured(EmailOptions options) =>
        options.Enabled
        && Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        && !string.IsNullOrWhiteSpace(options.FromAddress) && MailAddress.TryCreate(options.FromAddress, out _)
        && !string.IsNullOrWhiteSpace(options.SmtpHost);

    public static void ValidateForVerification(EmailOptions options)
    {
        if (!options.Enabled)
            throw new InvalidOperationException("Authentication:RequireEmailVerification needs Email:Enabled=true and SMTP settings.");
        if (!Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Email:PublicBaseUrl must be an absolute HTTP or HTTPS URL when email verification is enabled.");
        if (string.IsNullOrWhiteSpace(options.FromAddress) || !MailAddress.TryCreate(options.FromAddress, out _))
            throw new InvalidOperationException("Email:FromAddress must be a valid email address when email verification is enabled.");
        if (string.IsNullOrWhiteSpace(options.SmtpHost))
            throw new InvalidOperationException("Email:SmtpHost is required when email verification is enabled.");
    }
}
