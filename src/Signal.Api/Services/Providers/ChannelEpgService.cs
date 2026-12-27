using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Providers;

namespace Signal.Api.Services.Providers;

/// <summary>
/// Reads the provider EPG for a single live channel. Guide data is transient
/// (fetched from the provider and cached in memory), so notifications about
/// programmes resolve their titles through this service at fire time.
/// </summary>
public interface IChannelEpgService
{
    Task<IReadOnlyList<EpgProgram>> GetChannelProgrammesAsync(int channelId, CancellationToken cancellationToken = default);
}

public sealed class ChannelEpgService(
    SignalDbContext db,
    IDataProtectionProvider protection,
    IHttpClientFactory clients,
    IMemoryCache cache) : IChannelEpgService
{
    public async Task<IReadOnlyList<EpgProgram>> GetChannelProgrammesAsync(int channelId, CancellationToken cancellationToken = default)
    {
        var source = await db.Channels.AsNoTracking()
            .Where(channel => channel.Id == channelId && channel.IsAvailable)
            .Select(channel => new { channel.Id, channel.ProviderId, channel.ExternalId, channel.EpgChannelId, channel.Provider.Type, channel.Provider.ProtectedCredentials })
            .SingleOrDefaultAsync(cancellationToken);
        if (source is null) return [];
        if (string.IsNullOrWhiteSpace(source.EpgChannelId) && source.Type == "m3u") return [];

        if (source.Type == "xtream")
        {
            return await cache.GetOrCreateAsync($"epg:channel:{source.Id}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                var credentials = JsonSerializer.Deserialize<ProviderCredentials>(
                    protection.CreateProtector("Signal.ProviderCredentials.v1").Unprotect(source.ProtectedCredentials));
                if (credentials is null) return Array.Empty<EpgProgram>();
                if (string.IsNullOrWhiteSpace(source.ExternalId)) return Array.Empty<EpgProgram>();
                var http = clients.CreateClient("providers");
                return await new XtreamClient(http, new Uri(credentials.Url), credentials.Username!, credentials.Password!).GetShortEpgAsync(source.ExternalId, cancellationToken);
            }) ?? Array.Empty<EpgProgram>();
        }

        var providerPrograms = await cache.GetOrCreateAsync($"epg:provider:{source.ProviderId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var credentials = JsonSerializer.Deserialize<ProviderCredentials>(
                protection.CreateProtector("Signal.ProviderCredentials.v1").Unprotect(source.ProtectedCredentials));
            if (credentials is null) return Array.Empty<EpgProgram>();
            var http = clients.CreateClient("epg");
            var guideUri = await new M3uClient(http).GetGuideUriAsync(new Uri(credentials.Url), cancellationToken);
            if (guideUri is null) return Array.Empty<EpgProgram>();
            using var response = await http.GetAsync(guideUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await XmlTvParser.ParseAsync(stream, now: null, cancellationToken: cancellationToken);
        }) ?? Array.Empty<EpgProgram>();

        return providerPrograms.Where(programme => StringComparer.Ordinal.Equals(programme.ChannelId, source.EpgChannelId)).ToArray();
    }
}