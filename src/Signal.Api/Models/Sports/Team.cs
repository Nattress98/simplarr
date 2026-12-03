namespace Signal.Api.Models.Sports;

/// <summary>
/// A football team. ExternalId is the identifier used by the configured
/// fixture provider so that synchronisation stays idempotent.
/// </summary>
public sealed class Team
{
    public int Id { get; set; }
    public string ExternalId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ShortName { get; set; }
    public string? LogoUrl { get; set; }
    public string? Country { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Team representation returned by the public API.</summary>
public sealed record TeamSummary(
    int Id,
    string Name,
    string? ShortName,
    string? LogoUrl,
    string? Country);

/// <summary>Page of teams.</summary>
public sealed record TeamPage(
    IReadOnlyList<TeamSummary> Items,
    int TotalCount,
    int Page,
    int PageSize);
