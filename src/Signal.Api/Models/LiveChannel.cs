namespace Signal.Api.Models;

public sealed class LiveChannel
{
    public int Id { get; set; }
    public int ProviderId { get; set; }
    public IptvProvider Provider { get; set; } = null!;
    public string SyncKey { get; set; } = "";
    public string? ExternalId { get; set; }
    public string OriginalName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? LogoUrl { get; set; }
    public string? Category { get; set; }
    public string? Language { get; set; }
    public string? Country { get; set; }
    public string? ChannelNumber { get; set; }
    public string? EpgChannelId { get; set; }
    public string? Quality { get; set; }
    public string SearchText { get; set; } = "";
    public string ProtectedStreamUrl { get; set; } = "";
    public bool IsAvailable { get; set; }
}

public sealed class UserChannelState
{
    public string WorkspaceId { get; set; } = "";
    public int ChannelId { get; set; }
    public LiveChannel Channel { get; set; } = null!;
    public bool IsFavorite { get; set; }
    public DateTime LastSeenAtUtc { get; set; }
    public DateTime PlayedAtUtc { get; set; }
    public int PlayCount { get; set; }
}

public sealed record LiveChannelSummary(
    int Id, int ProviderId, string ProviderName, string Name, string OriginalName,
    string? LogoUrl, string? Category, string? Language, string? Country,
    string? ChannelNumber, string? Quality, string? EpgChannelId, bool IsFavorite, DateTime LastSeenAtUtc, DateTime PlayedAtUtc, int PlayCount);

public sealed record LiveChannelPage(
    IReadOnlyList<LiveChannelSummary> Items, int TotalCount, int Page, int PageSize,
    IReadOnlyList<string> Categories, IReadOnlyList<string> Languages, IReadOnlyList<string> Qualities);

public sealed record ProviderSyncResult(int ProviderId, int ChannelCount, int AddedCount, int UpdatedCount, DateTime SyncedAtUtc);

public sealed record PlaybackResolution(string Url, bool IsHls, bool IsTransportStream);

public sealed record EpgProgram(string ChannelId, string Title, string? Description, DateTimeOffset StartUtc, DateTimeOffset StopUtc, bool IsNow);
