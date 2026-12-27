using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Xml;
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
    IConfiguration configuration,
    ILogger<ProviderEpgCatalog> logger) : IProviderEpgCatalog
{
    public async Task<IReadOnlyList<ChannelProgramme>> GetSportsProgrammesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        var eligible = db.Channels
            .AsNoTracking()
            .Include(channel => channel.Provider)
            .Where(channel => channel.IsAvailable);
        // Unowned providers are legacy shared data. When authentication is
        // enabled they are hidden from every user and must never be queried,
        // even for the shared sports catalogue.
        if (configuration.GetValue<bool>("Authentication:Enabled"))
            eligible = eligible.Where(channel => channel.Provider.OwnerUserId != null);

        var channels = await eligible
            .Where(channel =>
                (channel.Category != null && EF.Functions.Like(channel.Category, "%sport%")) ||
                EF.Functions.Like(channel.Name, "%sport%") ||
                EF.Functions.Like(channel.Name, "%football%") ||
                EF.Functions.Like(channel.Name, "%deport%") ||
                EF.Functions.Like(channel.Name, "%soccer%"))
            .ToListAsync(cancellationToken);

        if (channels.Count == 0) return [];

        logger.LogInformation("Sports EPG: {ChannelCount} sports-like channels are eligible for guide lookups.", channels.Count);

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
                    : await GetXtreamProgrammesAsync(credentials, providerGroup.ToArray(), fromUtc, toUtc, cancellationToken);
                results.AddRange(programmes);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException or UriFormatException or XmlException)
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

        var http = clients.CreateClient("epg");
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
            cancellationToken: cancellationToken,
            channelIds: GetEpgChannelIds(channels));

        return MapProgrammesToChannels(programmes, channels);
    }

    private async Task<IReadOnlyList<ChannelProgramme>> GetXtreamProgrammesAsync(
        ProviderCredentials credentials,
        IReadOnlyList<LiveChannel> channels,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(credentials.Url, UriKind.Absolute, out var server)) return [];
        if (string.IsNullOrWhiteSpace(credentials.Username) || string.IsNullOrWhiteSpace(credentials.Password)) return [];

        // The XMLTV guide is one request for every channel and avoids the
        // provider's aggressive short-EPG rate limit. Fall back to per-channel
        // short EPG only when the guide is unavailable or empty.
        var guide = await GetXtreamGuideAsync(server, credentials, channels, fromUtc, toUtc, cancellationToken);
        if (guide.Count > 0) return guide;

        return await GetXtreamShortEpgAsync(server, credentials, channels, cancellationToken);
    }

    private async Task<IReadOnlyList<ChannelProgramme>> GetXtreamGuideAsync(
        Uri server,
        ProviderCredentials credentials,
        IReadOnlyList<LiveChannel> channels,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken)
    {
        var channelIds = GetEpgChannelIds(channels);
        if (channelIds.Count == 0) return [];

        var root = server.ToString().TrimEnd('/') + "/";
        var query = $"username={Uri.EscapeDataString(credentials.Username!)}&password={Uri.EscapeDataString(credentials.Password!)}";
        var http = clients.CreateClient("epg");

        try
        {
            using var response = await http.GetAsync(
                new Uri(root + "xmltv.php?" + query),
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var programmes = await XmlTvParser.ParseAsync(
                stream,
                channelId: null,
                now: null,
                fromUtc: new DateTimeOffset(fromUtc, TimeSpan.Zero),
                untilUtc: new DateTimeOffset(toUtc, TimeSpan.Zero),
                cancellationToken: cancellationToken,
                channelIds: channelIds);

            var mapped = MapProgrammesToChannels(programmes, channels);
            logger.LogInformation(
                "Sports EPG: Xtream guide returned {ProgrammeCount} programmes for {ChannelCount} channels.",
                mapped.Count, mapped.Select(item => item.Channel.Id).Distinct().Count());
            return mapped;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The Xtream XMLTV guide timed out; falling back to short EPG.");
            return [];
        }
        catch (Exception exception) when (exception is HttpRequestException or XmlException or InvalidDataException or IOException)
        {
            logger.LogWarning(exception, "The Xtream XMLTV guide could not be loaded; falling back to short EPG.");
            return [];
        }
    }

    private async Task<IReadOnlyList<ChannelProgramme>> GetXtreamShortEpgAsync(
        Uri server,
        ProviderCredentials credentials,
        IReadOnlyList<LiveChannel> channels,
        CancellationToken cancellationToken)
    {
        var http = clients.CreateClient("providers");
        var client = new XtreamClient(http, server, credentials.Username!, credentials.Password!);
        var results = new ConcurrentBag<ChannelProgramme>();

        // Channels that share an EPG channel id share the same listings, so one
        // request per guide id is enough.
        var limit = options.Value.MaxEpgChannels;
        var groups = channels
            .Where(channel => !string.IsNullOrWhiteSpace(channel.ExternalId))
            .GroupBy(
                channel => string.IsNullOrWhiteSpace(channel.EpgChannelId)
                    ? $"id:{channel.ExternalId}"
                    : $"epg:{channel.EpgChannelId}",
                StringComparer.Ordinal)
            .Select(group => group.ToArray());
        if (limit > 0) groups = groups.Take(limit);
        var targets = groups.ToArray();
        if (targets.Length == 0) return [];

        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, options.Value.EpgRequestConcurrency),
                CancellationToken = cancellationToken
            },
            async (group, token) =>
            {
                var channel = group[0];
                try
                {
                    var programmes = await FetchShortEpgWithRetryAsync(client, channel.ExternalId!, token);
                    foreach (var programme in programmes)
                        foreach (var target in group)
                            results.Add(new ChannelProgramme(target, programme));
                }
                catch (Exception exception) when (IsTransient(exception, token))
                {
                    logger.LogDebug(exception, "Short EPG could not be loaded for channel {ChannelId}.", channel.Id);
                }
            });

        var collected = results.ToArray();
        var covered = collected.Select(item => item.Channel.Id).Distinct().Count();
        logger.LogInformation(
            "Sports EPG: short EPG returned {ProgrammeCount} programmes for {CoveredChannels} of {TargetChannels} channels.",
            collected.Length, covered, targets.Length);
        return collected;
    }

    private static async Task<IReadOnlyList<EpgProgram>> FetchShortEpgWithRetryAsync(
        XtreamClient client,
        string streamId,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await client.GetShortEpgAsync(streamId, cancellationToken);
            }
            catch (HttpRequestException exception) when (
                exception.StatusCode == HttpStatusCode.TooManyRequests && attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << (attempt - 1)), cancellationToken);
            }
        }
    }

    private static bool IsTransient(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static HashSet<string> GetEpgChannelIds(IReadOnlyList<LiveChannel> channels) =>
        channels
            .Select(channel => channel.EpgChannelId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<ChannelProgramme> MapProgrammesToChannels(
        IReadOnlyList<EpgProgram> programmes,
        IReadOnlyList<LiveChannel> channels)
    {
        var byEpgId = channels
            .Where(channel => !string.IsNullOrWhiteSpace(channel.EpgChannelId))
            .GroupBy(channel => channel.EpgChannelId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        if (byEpgId.Count == 0) return [];

        return programmes
            .Where(programme => byEpgId.ContainsKey(programme.ChannelId))
            .SelectMany(programme => byEpgId[programme.ChannelId]
                .Select(channel => new ChannelProgramme(channel, programme)))
            .ToArray();
    }
}
