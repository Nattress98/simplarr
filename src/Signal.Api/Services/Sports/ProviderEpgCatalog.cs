using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Providers;

namespace Signal.Api.Services.Sports;

/// <summary>
/// Supplies EPG programmes for channels that can plausibly broadcast football.
/// The catalogue is read-only and never exposes provider credentials.
/// </summary>
public interface IProviderEpgCatalog
{
    Task<IReadOnlyList<ChannelProgramme>> GetSportsProgrammesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken = default);
}

public sealed class ProviderEpgCatalog(
    SignalDbContext db,
    IDataProtectionProvider protection,
    IHttpClientFactory clients,
    IOptions<SportsOptions> options,
    ILogger<ProviderEpgCatalog> logger) : IProviderEpgCatalog
{
    public async Task<IReadOnlyList<ChannelProgramme>> GetSportsProgrammesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        var channels = await db.Channels
            .AsNoTracking()
            .Include(channel => channel.Provider)
            .Where(channel => channel.IsAvailable)
            .Where(channel =>
                (channel.Category != null && EF.Functions.Like(channel.Category, "%sport%")) ||
                EF.Functions.Like(channel.Name, "%sport%") ||
                EF.Functions.Like(channel.Name, "%football%") ||
                EF.Functions.Like(channel.Name, "%deport%") ||
                EF.Functions.Like(channel.Name, "%soccer%"))
            .ToListAsync(cancellationToken);

        if (channels.Count == 0) return [];

        var results = new List<ChannelProgramme>();
        foreach (var providerGroup in channels.GroupBy(channel => channel.ProviderId))
        {
            var provider = providerGroup.First().Provider;
            if (provider is null) continue;

            try
            {
                var credentials = JsonSerializer.Deserialize<ProviderCredentials>(
                    protection.CreateProtector("Signal.ProviderCredentials.v1").Unprotect(provider.ProtectedCredentials));
                if (credentials is null) continue;

                var programmes = provider.Type == "m3u"
                    ? await GetM3uProgrammesAsync(credentials, providerGroup.ToArray(), fromUtc, toUtc, cancellationToken)
                    : await GetXtreamProgrammesAsync(credentials, providerGroup.ToArray(), cancellationToken);
                results.AddRange(programmes);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException or UriFormatException or System.Xml.XmlException)
            {
                logger.LogWarning(exception, "Sports EPG could not be loaded for provider {ProviderId}.", provider.Id);
            }
        }

        return results;
    }

    private async Task<IReadOnlyList<ChannelProgramme>> GetM3uProgrammesAsync(
        ProviderCredentials credentials,
        IReadOnlyList<LiveChannel> channels,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(credentials.Url, UriKind.Absolute, out var playlistUri)) return [];

        var http = clients.CreateClient("providers");
        var guideUri = await new M3uClient(http).GetGuideUriAsync(playlistUri, cancellationToken);
        if (guideUri is null) return [];

        using var response = await http.GetAsync(guideUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var programmes = await XmlTvParser.ParseAsync(
            stream,
            channelId: null,
            now: null,
            fromUtc: new DateTimeOffset(fromUtc, TimeSpan.Zero),
            untilUtc: new DateTimeOffset(toUtc, TimeSpan.Zero),
            cancellationToken: cancellationToken);

        var byEpgId = channels
            .Where(channel => !string.IsNullOrWhiteSpace(channel.EpgChannelId))
            .GroupBy(channel => channel.EpgChannelId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        return programmes
            .Where(programme => byEpgId.ContainsKey(programme.ChannelId))
            .SelectMany(programme => byEpgId[programme.ChannelId].Select(channel => new ChannelProgramme(channel, programme)))
            .ToArray();
    }

    private async Task<IReadOnlyList<ChannelProgramme>> GetXtreamProgrammesAsync(
        ProviderCredentials credentials,
        IReadOnlyList<LiveChannel> channels,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(credentials.Url, UriKind.Absolute, out var server)) return [];
        if (string.IsNullOrWhiteSpace(credentials.Username) || string.IsNullOrWhiteSpace(credentials.Password)) return [];

        var http = clients.CreateClient("providers");
        var client = new XtreamClient(http, server, credentials.Username, credentials.Password);
        var results = new ConcurrentBag<ChannelProgramme>();

        var limit = options.Value.MaxEpgChannels;
        var eligible = channels
            .Where(channel => !string.IsNullOrWhiteSpace(channel.ExternalId));
        if (limit > 0) eligible = eligible.Take(limit);
        var targets = eligible.ToArray();
        if (targets.Length == 0) return [];

        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, options.Value.EpgRequestConcurrency),
                CancellationToken = cancellationToken
            },
            async (channel, token) =>
            {
                try
                {
                    var programmes = await client.GetShortEpgAsync(channel.ExternalId!, token);
                    foreach (var programme in programmes)
                        results.Add(new ChannelProgramme(channel, programme));
                }
                catch (Exception exception) when (exception is HttpRequestException or JsonException)
                {
                    logger.LogDebug(exception, "Short EPG could not be loaded for channel {ChannelId}.", channel.Id);
                }
            });

        return results.ToArray();
    }
}
