namespace Signal.Api.Models.Sports;

/// <summary>
/// A football competition (league, cup or international tournament).
/// </summary>
public sealed class Competition
{
    public int Id { get; set; }
    public string ExternalId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public string? LogoUrl { get; set; }
    public string? Region { get; set; }
    public string? Country { get; set; }
    public string Sport { get; set; } = "Soccer";
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Competition representation returned by the public API.</summary>
public sealed record CompetitionSummary(
    int Id,
    string Name,
    string? Code,
    string? LogoUrl,
    string? Region,
    string? Country,
    string Sport = "Soccer");

/// <summary>Page of competitions.</summary>
public sealed record CompetitionPage(
    IReadOnlyList<CompetitionSummary> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyList<string> Regions,
    IReadOnlyList<string> Countries);
