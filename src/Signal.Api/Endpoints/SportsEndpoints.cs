using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models.Sports;
using Signal.Api.Services.Authentication;
using Signal.Api.Services.Sports;

namespace Signal.Api.Endpoints;

public static class SportsEndpoints
{
    public static RouteGroupBuilder MapSportsEndpoints(this IEndpointRouteBuilder endpoints, bool authenticationEnabled)
    {
        var group = endpoints.MapGroup("/api/v1/sports").WithTags("Sports");
        if (authenticationEnabled) group.RequireAuthorization();

        group.MapGet("/competitions", async (
            string? search, string? region, string? country, string? sport, int? page, int? pageSize,
            SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 48, 1, 100);
            var query = db.Competitions.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim()}%";
                query = query.Where(item => EF.Functions.Like(item.Name, pattern));
            }
            if (!string.IsNullOrWhiteSpace(region)) query = query.Where(item => item.Region == region);
            if (!string.IsNullOrWhiteSpace(country)) query = query.Where(item => item.Country == country);
            if (!string.IsNullOrWhiteSpace(sport)) query = query.Where(item => item.Sport == sport);

            var totalCount = await query.CountAsync(cancellationToken);
            var items = await query
                .OrderBy(item => item.Name)
                .Skip((pageNumber - 1) * limit)
                .Take(limit)
                .Select(item => new CompetitionSummary(item.Id, item.Name, item.Code, item.LogoUrl, item.Region, item.Country, item.Sport))
                .ToListAsync(cancellationToken);

            var regions = await db.Competitions.Where(item => item.Region != null)
                .Select(item => item.Region!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
            var countries = await db.Competitions.Where(item => item.Country != null)
                .Select(item => item.Country!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);

            return Results.Ok(new CompetitionPage(items, totalCount, pageNumber, limit, regions, countries));
        });

        group.MapGet("/competitions/{id:int}", async (int id, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var competition = await db.Competitions.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new CompetitionSummary(item.Id, item.Name, item.Code, item.LogoUrl, item.Region, item.Country, item.Sport))
                .SingleOrDefaultAsync(cancellationToken);
            return competition is null ? Results.NotFound() : Results.Ok(competition);
        });

        group.MapGet("/teams", async (
            string? search, int? page, int? pageSize,
            SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 48, 1, 100);
            var query = db.Teams.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim()}%";
                query = query.Where(item => EF.Functions.Like(item.Name, pattern) || (item.ShortName != null && EF.Functions.Like(item.ShortName, pattern)));
            }

            var totalCount = await query.CountAsync(cancellationToken);
            var items = await query.OrderBy(item => item.Name)
                .Skip((pageNumber - 1) * limit).Take(limit)
                .Select(item => new TeamSummary(item.Id, item.Name, item.ShortName, item.LogoUrl, item.Country))
                .ToListAsync(cancellationToken);
            return Results.Ok(new TeamPage(items, totalCount, pageNumber, limit));
        });

        group.MapGet("/teams/{id:int}", async (int id, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var team = await db.Teams.AsNoTracking().Where(item => item.Id == id)
                .Select(item => new TeamSummary(item.Id, item.Name, item.ShortName, item.LogoUrl, item.Country))
                .SingleOrDefaultAsync(cancellationToken);
            return team is null ? Results.NotFound() : Results.Ok(team);
        });

        group.MapGet("/teams/{id:int}/fixtures", async (
            int id, bool? live, int? page, int? pageSize, HttpContext context,
            SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 24, 1, 100);
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var query = FixtureQuery(db, owner)
                .Where(item => item.HomeTeamId == id || item.AwayTeamId == id);
            if (live == true) query = FilterByStatus(query, FixtureStatus.Live, DateTime.UtcNow);

            return Results.Ok(await PageAsync(query, pageNumber, limit, db, options.Value.AutoMatchThreshold, owner, workspace, cancellationToken));
        });

        group.MapGet("/fixtures", async (
            string? competitionId, int? teamId, string? team, string? status, bool? live, string? sport,
            DateTime? date, DateTime? from, DateTime? to, string? language, string? quality,
            int? page, int? pageSize, HttpContext context, SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 24, 1, 100);
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var query = FilterFixtures(db, owner, competitionId, teamId, team, status, live, sport, date, from, to, language, quality);
            return Results.Ok(await PageAsync(query, pageNumber, limit, db, options.Value.AutoMatchThreshold, owner, workspace, cancellationToken));
        });

        group.MapGet("/fixtures/live", async (
            string? language, string? sport, int? page, int? pageSize, HttpContext context,
            SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var pageNumber = Math.Max(1, page ?? 1);
            var limit = Math.Clamp(pageSize ?? 24, 1, 100);
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var query = FilterFixtures(
                db, owner, null, null, null, null, true, sport, null,
                DateTime.UtcNow.Date.AddDays(-1), DateTime.UtcNow.Date.AddDays(2),
                language, null);
            return Results.Ok(await PageAsync(query, pageNumber, limit, db, options.Value.AutoMatchThreshold, owner, workspace, cancellationToken));
        });

        group.MapGet("/fixtures/{id:int}", async (int id, HttpContext context, SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);
            var fixture = await FixtureQuery(db, owner).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (fixture is null) return Results.NotFound();
            var favorites = await LoadFavoriteChannelIdsAsync(db, workspace, fixture.Broadcasts.Select(broadcast => broadcast.ChannelId), cancellationToken);
            return Results.Ok(ToSummary(fixture, options.Value.AutoMatchThreshold, favorites));
        });

        group.MapGet("/fixtures/{id:int}/broadcasts", async (
            int id, string? language, string? quality, HttpContext context,
            SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var exists = await db.Fixtures.AnyAsync(item => item.Id == id, cancellationToken);
            if (!exists) return Results.NotFound();
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);

            var query = db.Broadcasts.AsNoTracking()
                .Include(item => item.Channel)!.ThenInclude(channel => channel!.Provider)
                .Where(item => item.FixtureId == id && item.Channel != null && item.Channel.Provider.OwnerUserId == owner);
            if (!string.IsNullOrWhiteSpace(language)) query = query.Where(item => item.Channel!.Language == language);
            if (!string.IsNullOrWhiteSpace(quality)) query = query.Where(item => item.Channel!.Quality == quality);

            var loaded = await query.ToListAsync(cancellationToken);
            var favorites = await LoadFavoriteChannelIdsAsync(db, workspace, loaded.Select(item => item.ChannelId), cancellationToken);
            var broadcasts = loaded
                .OrderByDescending(item => favorites.Contains(item.ChannelId))
                .ThenByDescending(item => item.MatchConfidence)
                .ThenByDescending(item => QualityRank(item.Channel!.Quality))
                .ThenBy(item => item.Channel!.Name)
                .ToArray();
            return Results.Ok(broadcasts.Select(item => ToBroadcast(item, options.Value.AutoMatchThreshold, favorites.Contains(item.ChannelId))).ToArray());
        });

        group.MapGet("/search", async (
            string? q, int? limit, HttpContext context, SignalDbContext db, IOptions<SportsOptions> options, CancellationToken cancellationToken) =>
        {
            var term = (q ?? "").Trim();
            var take = Math.Clamp(limit ?? 10, 1, 50);
            if (term.Length == 0) return Results.Ok(new SportsSearchResult([], [], []));
            var owner = WorkspaceContext.ProviderOwner(context, authenticationEnabled);
            var workspace = WorkspaceContext.WorkspaceId(context, authenticationEnabled);

            var pattern = $"%{term}%";
            var competitions = await db.Competitions.AsNoTracking()
                .Where(item => EF.Functions.Like(item.Name, pattern))
                .OrderBy(item => item.Name).Take(take)
                .Select(item => new CompetitionSummary(item.Id, item.Name, item.Code, item.LogoUrl, item.Region, item.Country, item.Sport))
                .ToListAsync(cancellationToken);
            var teams = await db.Teams.AsNoTracking()
                .Where(item => EF.Functions.Like(item.Name, pattern) || (item.ShortName != null && EF.Functions.Like(item.ShortName, pattern)))
                .OrderBy(item => item.Name).Take(take)
                .Select(item => new TeamSummary(item.Id, item.Name, item.ShortName, item.LogoUrl, item.Country))
                .ToListAsync(cancellationToken);
            var fixtures = await FixtureQuery(db, owner)
                .Where(item => EF.Functions.Like(item.HomeTeam!.Name, pattern) || EF.Functions.Like(item.AwayTeam!.Name, pattern) || EF.Functions.Like(item.Competition!.Name, pattern))
                .OrderBy(item => item.ScheduledAtUtc).Take(take)
                .ToListAsync(cancellationToken);
            var favorites = await LoadFavoriteChannelIdsAsync(db, workspace, fixtures.SelectMany(item => item.Broadcasts).Select(item => item.ChannelId), cancellationToken);

            return Results.Ok(new SportsSearchResult(competitions, teams, fixtures.Select(item => ToSummary(item, options.Value.AutoMatchThreshold, favorites)).ToArray()));
        });

        var syncEndpoint = group.MapPost("/sync", async (
            SportsSyncRequest? request, SportsSyncService sync, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = request?.Date is { } date
                    ? await sync.SyncAsync(date.Date, date.Date.AddDays(1), cancellationToken)
                    : request is { FromUtc: not null, ToUtc: not null }
                        ? await sync.SyncAsync(request.FromUtc.Value, request.ToUtc.Value, cancellationToken)
                        : await sync.SyncAsync(cancellationToken);
                return Results.Ok(result);
            }
            catch (SportsProviderException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });
        if (authenticationEnabled) syncEndpoint.RequireAuthorization(policy => policy.RequireRole("Administrator"));

        return group;
    }

    // Sports fixtures, competitions and teams are shared across the hosted
    // instance; broadcasts are filtered to channels owned by this workspace.
    private static IQueryable<Fixture> FixtureQuery(SignalDbContext db, string? owner) => db.Fixtures
        .AsNoTracking()
        .Include(item => item.Competition)
        .Include(item => item.HomeTeam)
        .Include(item => item.AwayTeam)
        .Include(item => item.Broadcasts.Where(broadcast => broadcast.Channel != null && broadcast.Channel.Provider.OwnerUserId == owner))
            .ThenInclude(broadcast => broadcast.Channel)!.ThenInclude(channel => channel!.Provider);

    private static IQueryable<Fixture> FilterFixtures(
        SignalDbContext db, string? owner, string? competitionId, int? teamId, string? team, string? status, bool? live, string? sport,
        DateTime? date, DateTime? from, DateTime? to, string? language, string? quality)
    {
        var query = FixtureQuery(db, owner);
        if (!string.IsNullOrWhiteSpace(competitionId))
        {
            // Accept a single competition id or a comma-separated multiselect list.
            var ids = competitionId.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => int.TryParse(value, out var id) ? id : (int?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToArray();
            if (ids.Length == 1) query = query.Where(item => item.CompetitionId == ids[0]);
            else if (ids.Length > 1) query = query.Where(item => ids.Contains(item.CompetitionId));
        }
        if (teamId.HasValue) query = query.Where(item => item.HomeTeamId == teamId.Value || item.AwayTeamId == teamId.Value);
        if (!string.IsNullOrWhiteSpace(sport))
        {
            // Accept a single sport or a comma-separated multiselect list (e.g. "Golf,Motorsport").
            var sports = sport.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (sports.Length == 1) query = query.Where(item => item.Competition!.Sport == sports[0]);
            else if (sports.Length > 1) query = query.Where(item => sports.Contains(item.Competition!.Sport));
        }
        if (!string.IsNullOrWhiteSpace(team))
        {
            var pattern = $"%{team.Trim()}%";
            query = query.Where(item => EF.Functions.Like(item.HomeTeam!.Name, pattern) || EF.Functions.Like(item.AwayTeam!.Name, pattern));
        }
        if (live == true) query = FilterByStatus(query, FixtureStatus.Live, DateTime.UtcNow);
        else if (!string.IsNullOrWhiteSpace(status)) query = FilterByStatus(query, status, DateTime.UtcNow);
        if (!string.IsNullOrWhiteSpace(language))
            query = query.Where(item => item.Broadcasts.Any(broadcast =>
                broadcast.Channel!.Language == language && broadcast.Channel.Provider.OwnerUserId == owner));
        if (!string.IsNullOrWhiteSpace(quality))
            query = query.Where(item => item.Broadcasts.Any(broadcast =>
                broadcast.Channel!.Quality == quality && broadcast.Channel.Provider.OwnerUserId == owner));

        // A single UTC day is the default view; date and from/to are half-open ranges.
        if (date.HasValue)
        {
            var dayStart = date.Value.Date;
            var dayEnd = dayStart.AddDays(1);
            query = query.Where(item => item.ScheduledAtUtc >= dayStart && item.ScheduledAtUtc < dayEnd);
        }
        else
        {
            var start = from ?? (to.HasValue ? (DateTime?)null : DateTime.UtcNow.Date);
            var end = to ?? (from.HasValue ? (DateTime?)null : DateTime.UtcNow.Date.AddDays(1));
            if (start.HasValue) query = query.Where(item => item.ScheduledAtUtc >= start.Value);
            if (end.HasValue) query = query.Where(item => item.ScheduledAtUtc < end.Value);
        }
        return query.OrderBy(item => item.ScheduledAtUtc);
    }

    private static IQueryable<Fixture> FilterByStatus(IQueryable<Fixture> query, string status, DateTime nowUtc)
    {
        var finishedBeforeUtc = nowUtc.AddMinutes(-FixtureStatus.SoccerMatchDurationMinutes);
        if (status == FixtureStatus.Live)
        {
            return query.Where(item =>
                ((item.Status == FixtureStatus.Live || item.Status == FixtureStatus.HalfTime) &&
                 (item.Competition!.Sport != "Soccer" || item.ScheduledAtUtc > finishedBeforeUtc)) ||
                (item.Status == FixtureStatus.Scheduled &&
                 item.Competition!.Sport == "Soccer" &&
                 item.ScheduledAtUtc <= nowUtc &&
                 item.ScheduledAtUtc > finishedBeforeUtc));
        }

        if (status == FixtureStatus.Finished)
        {
            return query.Where(item =>
                item.Status == FixtureStatus.Finished ||
                (item.Competition!.Sport == "Soccer" &&
                 item.ScheduledAtUtc <= finishedBeforeUtc &&
                 (item.Status == FixtureStatus.Scheduled ||
                  item.Status == FixtureStatus.Live ||
                  item.Status == FixtureStatus.HalfTime)));
        }

        return query.Where(item => item.Status == status);
    }

    private static async Task<FixturePage> PageAsync(
        IQueryable<Fixture> query, int pageNumber, int limit, SignalDbContext db, int autoMatchThreshold,
        string? owner, string workspace, CancellationToken cancellationToken)
    {
        var totalCount = await query.CountAsync(cancellationToken);
        var fixtures = await query.Skip((pageNumber - 1) * limit).Take(limit).ToListAsync(cancellationToken);
        var favorites = await LoadFavoriteChannelIdsAsync(db, workspace, fixtures.SelectMany(item => item.Broadcasts).Select(item => item.ChannelId), cancellationToken);

        var competitions = await db.Competitions.AsNoTracking().OrderBy(item => item.Name)
            .Select(item => new CompetitionSummary(item.Id, item.Name, item.Code, item.LogoUrl, item.Region, item.Country, item.Sport))
            .ToListAsync(cancellationToken);
        var languages = await db.Channels.AsNoTracking().Where(item => item.IsAvailable && item.Provider.OwnerUserId == owner && item.Language != null)
            .Select(item => item.Language!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        var qualities = await db.Channels.AsNoTracking().Where(item => item.IsAvailable && item.Provider.OwnerUserId == owner && item.Quality != null)
            .Select(item => item.Quality!).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        var sports = await db.Competitions.AsNoTracking()
            .Select(item => item.Sport).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);

        return new FixturePage(
            fixtures.Select(item => ToSummary(item, autoMatchThreshold, favorites)).ToArray(),
            totalCount, pageNumber, limit, competitions, languages, qualities, sports);
    }

    private static async Task<HashSet<int>> LoadFavoriteChannelIdsAsync(
        SignalDbContext db, string workspace, IEnumerable<int> channelIds, CancellationToken cancellationToken)
    {
        var ids = channelIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var favorites = await db.UserChannelStates.AsNoTracking()
            .Where(state => state.WorkspaceId == workspace && state.IsFavorite && ids.Contains(state.ChannelId))
            .Select(state => state.ChannelId)
            .ToListAsync(cancellationToken);
        return favorites.ToHashSet();
    }

    private static FixtureSummary ToSummary(Fixture fixture, int autoMatchThreshold, IReadOnlySet<int> favoriteChannelIds) => new(
        fixture.Id,
        fixture.CompetitionId,
        fixture.Competition?.Name ?? "",
        fixture.HomeTeam is null ? null : ToTeam(fixture.HomeTeam),
        fixture.AwayTeam is null ? null : ToTeam(fixture.AwayTeam),
        fixture.ScheduledAtUtc,
        FixtureStatus.AtTime(fixture.Status, fixture.Competition?.Sport, fixture.ScheduledAtUtc, DateTime.UtcNow),
        fixture.HomeScore,
        fixture.AwayScore,
        fixture.Broadcasts
            .Where(broadcast => broadcast.Channel is not null)
            .OrderByDescending(broadcast => favoriteChannelIds.Contains(broadcast.ChannelId))
            .ThenByDescending(broadcast => broadcast.MatchConfidence)
            .ThenByDescending(broadcast => QualityRank(broadcast.Channel!.Quality))
            .ThenBy(broadcast => broadcast.Channel!.Name)
            .Select(broadcast => ToBroadcast(broadcast, autoMatchThreshold, favoriteChannelIds.Contains(broadcast.ChannelId)))
            .ToArray(),
        fixture.Competition?.Sport ?? "Soccer",
        fixture.Name,
        fixture.Venue,
        fixture.HasExactStartTime,
        ToSessions(fixture));

    private static IReadOnlyList<FixtureSessionSummary>? ToSessions(Fixture fixture)
    {
        if (string.IsNullOrWhiteSpace(fixture.SessionsJson)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<FixtureSessionSummary>>(fixture.SessionsJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int QualityRank(string? quality) => quality?.ToUpperInvariant() switch
    {
        "8K" or "4K" or "UHD" => 4,
        "FHD" => 3,
        "HD" => 2,
        "SD" => 1,
        _ => 0
    };

    private static TeamSummary ToTeam(Team team) =>
        new(team.Id, team.Name, team.ShortName, team.LogoUrl, team.Country);

    private static BroadcastSummary ToBroadcast(Broadcast broadcast, int autoMatchThreshold, bool isFavorite) => new(
        broadcast.Id,
        broadcast.ChannelId,
        broadcast.Channel?.ProviderId ?? 0,
        broadcast.Channel?.Provider?.Name ?? "",
        broadcast.Channel?.Name ?? "Unknown channel",
        broadcast.Channel?.LogoUrl,
        broadcast.Channel?.Category,
        broadcast.Channel?.Language,
        broadcast.Channel?.Quality,
        broadcast.ProgrammeTitle,
        broadcast.StartUtc,
        broadcast.EndUtc,
        broadcast.MatchConfidence,
        broadcast.MatchConfidence < autoMatchThreshold,
        isFavorite);

    public sealed record SportsSyncRequest(DateTime? FromUtc, DateTime? ToUtc, DateTime? Date);
    public sealed record SportsSearchResult(
        IReadOnlyList<CompetitionSummary> Competitions,
        IReadOnlyList<TeamSummary> Teams,
        IReadOnlyList<FixtureSummary> Fixtures);
}
