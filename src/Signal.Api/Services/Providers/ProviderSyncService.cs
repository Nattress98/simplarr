using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Authentication;

namespace Signal.Api.Services.Providers;

public sealed class ProviderSyncService(
    SignalDbContext db,
    IDataProtectionProvider protection,
    IHttpClientFactory clients,
    IMemoryCache cache)
{
    private static readonly Regex QualityRegex = new(@"\b(4K|UHD|FHD|HD|SD)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public async Task<ProviderSyncResult?> SyncAsync(int providerId, string? ownerUserId, CancellationToken cancellationToken)
    {
        var provider = await db.Providers.SingleOrDefaultAsync(
            item => item.Id == providerId && item.OwnerUserId == ownerUserId, cancellationToken);
        if (provider is null) return null;

        var credentials = JsonSerializer.Deserialize<ProviderCredentials>(
            protection.CreateProtector("Signal.ProviderCredentials.v1").Unprotect(provider.ProtectedCredentials));
        if (credentials is null) throw new InvalidDataException("Stored provider settings could not be read.");

        var http = clients.CreateClient("providers");
        var incoming = provider.Type == "m3u"
            ? await new M3uClient(http).GetChannelsAsync(new Uri(credentials.Url), cancellationToken)
            : await new XtreamClient(http, new Uri(credentials.Url), credentials.Username!, credentials.Password!).GetLiveChannelsAsync(cancellationToken);

        var existing = await db.Channels.Where(channel => channel.ProviderId == provider.Id).ToListAsync(cancellationToken);
        var byKey = existing.ToDictionary(channel => channel.SyncKey, StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        foreach (var channel in existing) channel.IsAvailable = false;

        var added = 0;
        var updated = 0;
        var streamProtector = protection.CreateProtector("Signal.ChannelStreamUrl.v1");
        foreach (var source in incoming)
        {
            var syncKey = CreateSyncKey(source);
            if (!byKey.TryGetValue(syncKey, out var target))
            {
                target = new LiveChannel { ProviderId = provider.Id, SyncKey = syncKey };
                db.Channels.Add(target);
                byKey.Add(syncKey, target);
                added++;
            }
            else updated++;

            target.ExternalId = source.ExternalId;
            target.OriginalName = source.OriginalName;
            target.Name = source.DisplayName ?? source.OriginalName;
            target.LogoUrl = source.LogoUrl;
            target.Category = source.Category;
            target.Language = ChannelLanguage.Resolve(source.Language, source.Country, source.Category);
            target.Country = source.Country;
            target.ChannelNumber = source.ChannelNumber;
            target.EpgChannelId = source.EpgChannelId;
            target.Quality = GetQuality(source);
            target.SearchText = ChannelSearch.Normalize(string.Join(' ', new[] { target.Name, target.OriginalName, target.Category, target.ChannelNumber, provider.Name }.Where(value => !string.IsNullOrWhiteSpace(value))));
            target.ProtectedStreamUrl = streamProtector.Protect(source.StreamUrl);
            target.IsAvailable = true;
        }

        provider.LastSyncedAtUtc = now;
        provider.LastChannelCount = incoming.Count;
        await db.SaveChangesAsync(cancellationToken);
        cache.Remove($"channels:facets:{WorkspaceContext.WorkspaceForOwner(provider.OwnerUserId)}");

        return new ProviderSyncResult(provider.Id, incoming.Count, added, updated, now);
    }

    private static string CreateSyncKey(ProviderChannel channel)
    {
        var identity = !string.IsNullOrWhiteSpace(channel.ExternalId)
            ? $"id:{channel.ExternalId}|name:{channel.OriginalName}|category:{channel.Category}|number:{channel.ChannelNumber}"
            : $"url:{channel.StreamUrl}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string? GetQuality(ProviderChannel channel)
    {
        var name = channel.DisplayName ?? channel.OriginalName;
        var match = QualityRegex.Match(name);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }
}
