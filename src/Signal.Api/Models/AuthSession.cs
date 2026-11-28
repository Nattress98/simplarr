namespace Signal.Api.Models;

public sealed class AuthSession
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string AccessTokenHash { get; set; } = "";
    public string RefreshTokenHash { get; set; } = "";
    public DateTimeOffset AccessExpiresAtUtc { get; set; }
    public DateTimeOffset RefreshExpiresAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}
