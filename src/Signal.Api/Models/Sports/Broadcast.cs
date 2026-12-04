namespace Signal.Api.Models.Sports;

/// <summary>
/// Evidence that a channel is broadcasting a fixture, derived from EPG data.
/// The stream URL is deliberately not stored here; playback is resolved from
/// the channel on demand so credentials never end up in sports responses.
/// </summary>
public sealed class Broadcast
{
    public int Id { get; set; }
    public int FixtureId { get; set; }
    public int ChannelId { get; set; }
    public string? ProgrammeTitle { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public int MatchConfidence { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public Fixture? Fixture { get; set; }
    public Signal.Api.Models.LiveChannel? Channel { get; set; }
}

/// <summary>Broadcast option returned with a fixture.</summary>
public sealed record BroadcastSummary(
    int Id,
    int ChannelId,
    int ProviderId,
    string ProviderName,
    string ChannelName,
    string? LogoUrl,
    string? Category,
    string? Language,
    string? Quality,
    string? ProgrammeTitle,
    DateTime StartUtc,
    DateTime EndUtc,
    int MatchConfidence,
    bool IsProvisional,
    bool IsFavorite);
