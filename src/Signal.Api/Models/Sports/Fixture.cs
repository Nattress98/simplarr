namespace Signal.Api.Models.Sports;

/// <summary>
/// A scheduled football fixture. Broadcasts are resolved separately from
/// provider EPG data and reference the fixture rather than duplicating it.
/// </summary>
public sealed class Fixture
{
    public int Id { get; set; }
    public string ExternalId { get; set; } = "";
    public int CompetitionId { get; set; }
    public int? HomeTeamId { get; set; }
    public int? AwayTeamId { get; set; }
    /// <summary>Event title for non-team sports such as golf and Formula 1.</summary>
    public string? Name { get; set; }
    public string? Venue { get; set; }
    public DateTime ScheduledAtUtc { get; set; }
    /// <summary>
    /// False when the provider only supplied a calendar date (midnight UTC is a
    /// placeholder, not a real start time), as with some darts and golf events.
    /// </summary>
    public bool HasExactStartTime { get; set; } = true;
    /// <summary>
    /// JSON-serialised session schedule for multi-session events such as darts
    /// days (e.g. afternoon and evening sessions). Null when the event has a
    /// single known start time.
    /// </summary>
    public string? SessionsJson { get; set; }
    public string Status { get; set; } = FixtureStatus.Scheduled;
    public int? HomeScore { get; set; }
    public int? AwayScore { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public Competition? Competition { get; set; }
    public Team? HomeTeam { get; set; }
    public Team? AwayTeam { get; set; }
    public ICollection<Broadcast> Broadcasts { get; set; } = new List<Broadcast>();
}

/// <summary>Normalised fixture status values used by the API and UI.</summary>
public static class FixtureStatus
{
    public const int SoccerMatchDurationMinutes = 150;

    public const string Scheduled = "Scheduled";
    public const string Live = "Live";
    public const string HalfTime = "Half-time";
    public const string Finished = "Finished";
    public const string Postponed = "Postponed";
    public const string Cancelled = "Cancelled";
    public const string Suspended = "Suspended";

    public static bool IsLive(string status) =>
        status is Live or HalfTime;

    public static string AtTime(string status, string? sport, DateTime scheduledAtUtc, DateTime nowUtc)
    {
        if (!string.Equals(sport, "Soccer", StringComparison.OrdinalIgnoreCase) ||
            status is not (Scheduled or Live or HalfTime))
            return status;

        var elapsed = nowUtc - scheduledAtUtc;
        if (elapsed < TimeSpan.Zero) return status;
        if (elapsed >= TimeSpan.FromMinutes(SoccerMatchDurationMinutes)) return Finished;
        return status == Scheduled ? Live : status;
    }

    public static string FromProvider(string? status) => status?.ToUpperInvariant() switch
    {
        "IN_PLAY" or "LIVE" => Live,
        "PAUSED" or "HT" => HalfTime,
        "FINISHED" or "FT" or "AFT" or "PEN" or "AGG" or "AWARDED" => Finished,
        "POSTPONED" or "POSTP" => Postponed,
        "CANCELLED" or "CANS" => Cancelled,
        "SUSPENDED" or "INJ" => Suspended,
        "SCHEDULED" or "TIMED" or "NS" or "PENDING" or "PPL" => Scheduled,
        _ => Scheduled
    };
}

/// <summary>
/// One session of a multi-session fixture such as a darts day.
/// </summary>
public sealed record FixtureSessionSummary(string Label, DateTime StartUtc, DateTime? EndUtc);

/// <summary>Fixture representation returned by the public API.</summary>
public sealed record FixtureSummary(
    int Id,
    int CompetitionId,
    string CompetitionName,
    TeamSummary? HomeTeam,
    TeamSummary? AwayTeam,
    DateTime ScheduledAtUtc,
    string Status,
    int? HomeScore,
    int? AwayScore,
    IReadOnlyList<BroadcastSummary> Broadcasts,
    string Sport = "Soccer",
    string? Name = null,
    string? Venue = null,
    bool HasExactStartTime = true,
    IReadOnlyList<FixtureSessionSummary>? Sessions = null);

/// <summary>Page of fixtures with facets used to populate frontend filters.</summary>
public sealed record FixturePage(
    IReadOnlyList<FixtureSummary> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyList<CompetitionSummary> Competitions,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Qualities,
    IReadOnlyList<string> Sports);
