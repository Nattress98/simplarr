namespace Signal.Api.Models;

/// <summary>A provider-neutral view of a live channel.</summary>
public sealed record ProviderChannel(
    string? ExternalId,
    string OriginalName,
    string? DisplayName,
    string? LogoUrl,
    string? Category,
    string? Language,
    string? EpgChannelId,
    string StreamUrl,
    string? ChannelNumber = null,
    string? Country = null,
    string? Catchup = null,
    int? CatchupDays = null,
    string? ContainerExtension = null);
