namespace Signal.Api.Services.Sports;

/// <summary>
/// External football fixture source. Implementations translate provider data
/// into the provider-neutral records below; no provider types leak into the
/// rest of the application.
/// </summary>
public interface ISportsDataProvider
{
    /// <summary>Whether enough configuration exists to call the provider.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Returns competitions, teams and fixtures between the supplied UTC dates.
    /// </summary>
    Task<SportsDataSnapshot> GetSnapshotAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
}

/// <summary>Provider-neutral competition record.</summary>
public sealed record ExternalCompetition(
    string ExternalId,
    string Name,
    string? Code,
    string? Country,
    string? Region,
    string? LogoUrl,
    string Sport = "Soccer");

/// <summary>Provider-neutral team record.</summary>
public sealed record ExternalTeam(
    string ExternalId,
    string Name,
    string? ShortName,
    string? LogoUrl,
    string? Country);

/// <summary>
/// Provider-neutral fixture record. Team identifiers are optional so that
/// non-team events such as golf rounds and Formula 1 sessions can be imported
/// with a <see cref="Name"/> and <see cref="Venue"/> instead.
/// </summary>
public sealed record ExternalFixture(
    string ExternalId,
    string CompetitionExternalId,
    string? HomeTeamExternalId,
    string? AwayTeamExternalId,
    DateTime ScheduledAtUtc,
    string Status,
    int? HomeScore,
    int? AwayScore,
    string? Name = null,
    string? Venue = null,
    bool HasExactStartTime = true,
    IReadOnlyList<ExternalFixtureSession>? Sessions = null);

/// <summary>
/// One session of a multi-session event such as a darts day (afternoon and
/// evening sessions). <see cref="EndUtc"/> is derived from the next session's
/// start where the provider does not state it, and is null for the final session.
/// </summary>
public sealed record ExternalFixtureSession(string Label, DateTime StartUtc, DateTime? EndUtc);

/// <summary>A complete snapshot from an external fixture provider.</summary>
public sealed record SportsDataSnapshot(
    IReadOnlyList<ExternalCompetition> Competitions,
    IReadOnlyList<ExternalTeam> Teams,
    IReadOnlyList<ExternalFixture> Fixtures)
{
    public static SportsDataSnapshot Empty { get; } = new([], [], []);
}

/// <summary>Thrown when a configured external provider cannot be reached.</summary>
public sealed class SportsProviderException(string message, Exception? innerException = null)
    : Exception(message, innerException);
