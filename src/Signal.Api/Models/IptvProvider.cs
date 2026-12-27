namespace Signal.Api.Models;

public sealed class IptvProvider
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string? OwnerUserId { get; set; }
    public string ProtectedCredentials { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastTestedAtUtc { get; set; }
    public DateTime? LastSyncedAtUtc { get; set; }
    public int? LastChannelCount { get; set; }
}

public sealed record ProviderCredentials(string Url, string? Username, string? Password);
public sealed record CreateProviderRequest(string? Name, string? Type, string? Url, string? Username, string? Password);
public sealed record ProviderSummary(int Id, string Name, string Type, DateTime CreatedAtUtc, DateTime? LastTestedAtUtc, DateTime? LastSyncedAtUtc, int? LastChannelCount);
public sealed record ProviderChannelSummary(string Name, string? Category, string? Language, string? Country, string? ChannelNumber, string? LogoUrl, string? EpgChannelId, string? ContainerExtension);
public sealed record ProviderTestResult(int ChannelCount, IReadOnlyList<ProviderChannelSummary> Channels);
