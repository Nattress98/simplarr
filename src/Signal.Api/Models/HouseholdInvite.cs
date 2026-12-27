namespace Signal.Api.Models;

public sealed class HouseholdInvite
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string InviterUserId { get; set; } = "";
    public string HouseholdOwnerUserId { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
}
