using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Authentication;
using Signal.Api.Services.Providers;

namespace Signal.Api.Endpoints;

public static class ChannelEndpoints
{
    public static RouteGroupBuilder MapChannelEndpoints(this IEndpointRouteBuilder endpoints, bool authenticationEnabled)
    {
        var group = endpoints.MapGroup("/api/v1/channels").WithTags("Channels");
        if (authenticationEnabled) group.RequireAuthorization();

        group.MapGet("/", async (
            string? search, string? category, int? providerId, string? language, string? quality,
            bool? favorites, int? page, int? pageSize,
            HttpContext context, SignalDbContext db, IMemoryCache cache, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 48, 1, 100);
            var available = db.Channels.AsNoTracking().Where(channel => channel.IsAvailable && channel.Provider.OwnerUserId == owner);
            var facets = await cache.GetOrCreateAsync($"channels:facets:{WorkspaceContext.WorkspaceForOwner(owner)}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                var categories = await available.Where(channel => channel.Category != null).Select(channel => channel.Category!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
                var languages = await available.Where(channel => channel.Language != null).Select(channel => channel.Language!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
                var qualities = await available.Where(channel => channel.Quality != null).Select(channel => channel.Quality!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
                return new ChannelFacets(categories, languages, qualities);
            });

            var filtered = available;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var terms = ChannelSearch.Normalize(search).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var term in terms)
                {
                    var pattern = $"%{term}%";
                    filtered = filtered.Where(channel => EF.Functions.Like(channel.SearchText, pattern));
                }
            }
            if (!string.IsNullOrWhiteSpace(category)) filtered = filtered.Where(channel => channel.Category == category);
            if (providerId.HasValue) filtered = filtered.Where(channel => channel.ProviderId == providerId.Value);
            if (!string.IsNullOrWhiteSpace(language)) filtered = filtered.Where(channel => channel.Language == language);
            if (!string.IsNullOrWhiteSpace(quality)) filtered = filtered.Where(channel => channel.Quality == quality);
            if (favorites == true)
                filtered = filtered.Where(channel => db.UserChannelStates.Any(state => state.WorkspaceId == workspace && state.ChannelId == channel.Id && state.IsFavorite));

            var totalCount = await filtered.CountAsync(cancellationToken);
            var rows = await (from channel in filtered
                              join saved in db.UserChannelStates.Where(state => state.WorkspaceId == workspace)
                                  on channel.Id equals saved.ChannelId into states
                              from state in states.DefaultIfEmpty()
                              orderby channel.Category, (state != null && state.IsFavorite) descending, channel.Name
                              select new { channel, providerName = channel.Provider.Name, state })
                .Skip((pageNumber - 1) * limit).Take(limit)
                .ToListAsync(cancellationToken);
            var items = rows.Select(row => ToSummary(row.channel, row.providerName, row.state)).ToArray();
            return Results.Ok(new LiveChannelPage(items, totalCount, pageNumber, limit,
                facets?.Categories ?? [], facets?.Languages ?? [], facets?.Qualities ?? []));
        });

        group.MapGet("/{id:int}", async (int id, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var row = await (from channel in db.Channels.AsNoTracking()
                                 .Where(item => item.Id == id && item.IsAvailable && item.Provider.OwnerUserId == owner)
                             join saved in db.UserChannelStates.Where(state => state.WorkspaceId == workspace)
                                 on channel.Id equals saved.ChannelId into states
                             from state in states.DefaultIfEmpty()
                             select new { channel, providerName = channel.Provider.Name, state }).SingleOrDefaultAsync(cancellationToken);
            return row is null ? Results.NotFound() : Results.Ok(ToSummary(row.channel, row.providerName, row.state));
        });

        group.MapPut("/{id:int}/favorite", async (
            int id, FavoriteChannelRequest request, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var channel = await db.Channels.SingleOrDefaultAsync(item => item.Id == id && item.Provider.OwnerUserId == owner, cancellationToken);
            if (channel is null) return Results.NotFound();
            var state = await db.UserChannelStates.SingleOrDefaultAsync(
                item => item.WorkspaceId == workspace && item.ChannelId == id, cancellationToken);
            if (state is null)
            {
                if (!request.IsFavorite) return Results.Ok(new { channel.Id, IsFavorite = false });
                state = new UserChannelState { WorkspaceId = workspace, ChannelId = id, IsFavorite = true };
                db.UserChannelStates.Add(state);
            }
            else
            {
                state.IsFavorite = request.IsFavorite;
            }
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { channel.Id, state.IsFavorite });
        });

        group.MapGet("/recent/watched", async (HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            const int maxChannels = 8;
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            // Frequently watched channels come first; the most recently seen
            // breaks ties so never-played channels still fill the row.
            var rows = await (from channel in db.Channels.AsNoTracking()
                                  .Where(item => item.IsAvailable && item.Provider.OwnerUserId == owner)
                              join state in db.UserChannelStates.Where(item => item.WorkspaceId == workspace && item.PlayCount > 0)
                                  on channel.Id equals state.ChannelId
                              orderby state.PlayCount descending, state.LastSeenAtUtc descending
                              select new { channel, providerName = channel.Provider.Name, state })
                .Take(maxChannels)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(row => ToSummary(row.channel, row.providerName, row.state)).ToArray());
        });

        group.MapPut("/{id:int}/played", async (int id, PlayedChannelRequest _, HttpContext context, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var channel = await db.Channels.SingleOrDefaultAsync(
                item => item.Id == id && item.IsAvailable && item.Provider.OwnerUserId == owner, cancellationToken);
            if (channel is null) return Results.NotFound();
            var state = await db.UserChannelStates.SingleOrDefaultAsync(
                item => item.WorkspaceId == workspace && item.ChannelId == id, cancellationToken);
            if (state is null)
            {
                state = new UserChannelState { WorkspaceId = workspace, ChannelId = id };
                db.UserChannelStates.Add(state);
            }
            var now = DateTime.UtcNow;
            state.LastSeenAtUtc = now;
            state.PlayedAtUtc = now;
            state.PlayCount++;
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { channel.Id, state.LastSeenAtUtc, state.PlayCount });
        });

        group.MapGet("/{id:int}/epg", async (
            int id, HttpContext context, SignalDbContext db, IChannelEpgService epg, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var exists = await db.Channels.AsNoTracking().AnyAsync(
                channel => channel.Id == id && channel.IsAvailable && channel.Provider.OwnerUserId == owner, cancellationToken);
            if (!exists) return Results.NotFound();

            try
            {
                return Results.Ok(await epg.GetChannelProgrammesAsync(id, cancellationToken));
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException or UriFormatException or System.Xml.XmlException)
            {
                return Results.Problem("The provider guide could not be loaded.", statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapGet("/{id:int}/play", async (
            int id, HttpContext context, SignalDbContext db, IDataProtectionProvider protection, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var protectedUrl = await db.Channels.AsNoTracking()
                .Where(channel => channel.Id == id && channel.IsAvailable && channel.Provider.OwnerUserId == owner)
                .Select(channel => channel.ProtectedStreamUrl)
                .SingleOrDefaultAsync(cancellationToken);
            if (protectedUrl is null) return Results.NotFound();

            var url = protection.CreateProtector("Signal.ChannelStreamUrl.v1").Unprotect(protectedUrl);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return Results.Problem("This channel does not have a supported browser stream URL.", statusCode: StatusCodes.Status422UnprocessableEntity);

            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            var path = uri.AbsolutePath;
            var isHls = path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase);
            var extension = Path.GetExtension(path);
            var isTransportStream = !isHls && (string.IsNullOrEmpty(extension) || extension.Equals(".ts", StringComparison.OrdinalIgnoreCase));
            return Results.Ok(new PlaybackResolution(uri.AbsoluteUri, isHls, isTransportStream));
        });

        return group;
    }

    private static LiveChannelSummary ToSummary(LiveChannel channel, string providerName, UserChannelState? state) => new(
        channel.Id, channel.ProviderId, providerName, channel.Name, channel.OriginalName,
        channel.LogoUrl, channel.Category, channel.Language, channel.Country,
        channel.ChannelNumber, channel.Quality, channel.EpgChannelId,
        state?.IsFavorite ?? false, state?.LastSeenAtUtc ?? default, state?.PlayedAtUtc ?? default, state?.PlayCount ?? 0);

    private sealed record ChannelFacets(IReadOnlyList<string> Categories, IReadOnlyList<string> Languages, IReadOnlyList<string> Qualities);
    public sealed record FavoriteChannelRequest(bool IsFavorite);
    public sealed record PlayedChannelRequest(string PlayedAt);
}
