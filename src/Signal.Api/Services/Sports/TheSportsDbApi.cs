using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Signal.Api.Models.Sports;

namespace Signal.Api.Services.Sports;

/// <summary>
/// Supplementary fixture source backed by TheSportsDB. It fills the gaps the
/// primary football provider leaves on its free tier: non-football sports such
/// as golf and Formula 1, plus extra soccer competitions like the FA Cup and
/// Europa League. The composite provider always prefers primary fixtures.
/// Rate limiting is applied to respect the free API's limits.
/// </summary>
public sealed class TheSportsDbApi(
    IHttpClientFactory httpClientFactory,
    IOptions<SportsOptions> options,
    ILogger<TheSportsDbApi> logger) : ISportsDataProvider
{
    private static readonly SemaphoreSlim RateLimitGate = new(1, 1);
    private static readonly object RateLimitLock = new();
    private static readonly Queue<DateTime> RequestTimestamps = new();
    private static readonly Dictionary<string, (string Country, string Region)> LeagueAreas = new(StringComparer.Ordinal)
    {
        ["4482"] = ("England", "Europe"),      // FA Cup
        ["4481"] = ("Europe", "Europe"),       // UEFA Europa League
        ["5071"] = ("Europe", "Europe"),       // UEFA Conference League
        ["4570"] = ("England", "Europe"),      // EFL Cup
        ["4483"] = ("Spain", "Europe"),        // Copa del Rey
        ["4506"] = ("Italy", "Europe"),        // Coppa Italia
        ["4485"] = ("Germany", "Europe"),      // DFB-Pokal
        ["4484"] = ("France", "Europe"),       // Coupe de France
        ["4370"] = ("International", "International"), // Formula 1
        ["4426"] = ("International", "International")  // European Tour golf
    };

    private readonly SportsOptions _options = options.Value;

    public bool IsConfigured =>
        _options.TheSportsDbEnabled && !string.IsNullOrWhiteSpace(_options.TheSportsDbApiKey);

    public async Task<SportsDataSnapshot> GetSnapshotAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return SportsDataSnapshot.Empty;
        if (toUtc <= fromUtc) return SportsDataSnapshot.Empty;

        var competitions = new Dictionary<string, ExternalCompetition>(StringComparer.Ordinal);
        var teams = new Dictionary<string, ExternalTeam>(StringComparer.Ordinal);
        var fixtures = new Dictionary<string, ExternalFixture>(StringComparer.Ordinal);

        var requests = new List<(DateTime Date, string? Sport, string? League)>();
        for (var date = fromUtc.Date; date < toUtc.Date; date = date.AddDays(1))
        {
            // Leagues come first so the extra soccer competitions (Europa League,
            // cups, and so on) show up promptly even when the rate limiter makes
            // the full window take several minutes.
            foreach (var league in _options.TheSportsDbLeagues.Where(value => !string.IsNullOrWhiteSpace(value)))
                requests.Add((date, null, league));
            foreach (var sport in _options.TheSportsDbSports.Where(value => !string.IsNullOrWhiteSpace(value)))
                requests.Add((date, sport, null));
        }

        // Serialise all TheSportsDB requests to respect the free API rate limit.
        var documents = new List<(DateTime Date, string? Sport, string? League, JsonDocument Document)>();
        foreach (var request in requests)
        {
            var doc = await FetchDayAsync(request.Date, request.Sport, request.League, cancellationToken);
            documents.Add((request.Date, request.Sport, request.League, doc));
        }

        // Parse sequentially so the shared collections are never mutated by
        // multiple threads at once.
        foreach (var doc in documents)
        {
            using (doc.Document)
                Parse(doc.Document.RootElement, competitions, teams, fixtures);
        }

        logger.LogInformation(
            "TheSportsDB returned {Fixtures} events across {Competitions} competitions.",
            fixtures.Count, competitions.Count);

        return new SportsDataSnapshot(competitions.Values.ToArray(), teams.Values.ToArray(), fixtures.Values.ToArray());
    }

    private async Task WaitForRateLimitAsync(CancellationToken cancellationToken)
    {
        var limit = Math.Max(1, _options.TheSportsDbRequestsPerMinute);
        var window = TimeSpan.FromMinutes(1);
        while (true)
        {
            TimeSpan wait;
            lock (RateLimitLock)
            {
                var now = DateTime.UtcNow;
                while (RequestTimestamps.Count > 0 && now - RequestTimestamps.Peek() >= window)
                    RequestTimestamps.Dequeue();
                if (RequestTimestamps.Count < limit)
                {
                    RequestTimestamps.Enqueue(now);
                    return;
                }
                wait = window - (now - RequestTimestamps.Peek());
            }
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private async Task<JsonDocument> FetchDayAsync(
        DateTime date,
        string? sport,
        string? league,
        CancellationToken cancellationToken)
    {
        await RateLimitGate.WaitAsync(cancellationToken);
        try
        {
            const int maxAttempts = 3;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                await WaitForRateLimitAsync(cancellationToken);
                var baseUrl = _options.TheSportsDbBaseUrl.TrimEnd('/');
                var key = Uri.EscapeDataString(_options.TheSportsDbApiKey);
                var url = $"{baseUrl}/api/v1/json/{key}/eventsday.php?d={date:yyyy-MM-dd}";
                if (!string.IsNullOrWhiteSpace(sport)) url += $"&s={Uri.EscapeDataString(sport)}";
                else if (!string.IsNullOrWhiteSpace(league)) url += $"&l={Uri.EscapeDataString(league)}";

                var client = httpClientFactory.CreateClient("sports");
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");

                HttpResponseMessage response;
                try
                {
                    response = await client.SendAsync(request, cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    throw new SportsProviderException("TheSportsDB could not be reached.", exception);
                }

                using (response)
                {
                    // The free API key is shared, so it is regularly saturated by
                    // other callers. Retry those transient failures instead of
                    // silently dropping a whole day of fixtures.
                    if (IsTransient(response.StatusCode) && attempt < maxAttempts)
                    {
                        var delay = RetryDelay(response, attempt);
                        logger.LogWarning(
                            "TheSportsDB returned {Status} for {Url}; retrying in {Delay}s (attempt {Attempt}/{Max}).",
                            (int)response.StatusCode, url, (int)delay.TotalSeconds, attempt, maxAttempts);
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        // The supplement is optional, so one bad day must not discard
                        // the rest of the snapshot. Free keys are also rate limited.
                        logger.LogWarning(
                            "TheSportsDB returned {Status} for {Url}; skipping that day.",
                            (int)response.StatusCode, url);
                        return JsonDocument.Parse("""{"events":null}""");
                    }

                    try
                    {
                        return await JsonDocument.ParseAsync(
                            await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                    }
                    catch (JsonException exception)
                    {
                        logger.LogWarning(exception, "TheSportsDB returned an invalid payload for {Url}; skipping that day.", url);
                        return JsonDocument.Parse("""{"events":null}""");
                    }
                }
            }

            return JsonDocument.Parse("""{"events":null}""");
        }
        finally
        {
            RateLimitGate.Release();
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (response.Headers.RetryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        // The public key is rate limited per minute, so wait long enough for the
        // window to move before trying again.
        return TimeSpan.FromSeconds(Math.Min(60, 15 * attempt));
    }

    private static void Parse(
        JsonElement root,
        Dictionary<string, ExternalCompetition> competitions,
        Dictionary<string, ExternalTeam> teams,
        Dictionary<string, ExternalFixture> fixtures)
    {
        if (!root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
            return;

        foreach (var item in events.EnumerateArray())
        {
            var eventId = ReadString(item, "idEvent");
            var leagueId = ReadString(item, "idLeague");
            var leagueName = ReadString(item, "strLeague");
            var eventName = ReadString(item, "strEvent");
            var scheduled = ReadDate(item);
            if (eventId is null || leagueId is null || string.IsNullOrWhiteSpace(leagueName) ||
                string.IsNullOrWhiteSpace(eventName) || scheduled is null)
                continue;

            var sport = ReadString(item, "strSport") ?? "Soccer";
            var competitionKey = $"tsdb:league:{leagueId}";
            if (!competitions.ContainsKey(competitionKey))
            {
                var area = LeagueAreas.TryGetValue(leagueId, out var known)
                    ? known
                    : (Country: ReadString(item, "strCountry"), Region: (string?)null);
                competitions[competitionKey] = new ExternalCompetition(
                    competitionKey,
                    leagueName,
                    null,
                    area.Country,
                    area.Region,
                    ReadString(item, "strLeagueBadge"),
                    sport);
            }

            var homeId = ReadString(item, "idHomeTeam");
            var awayId = ReadString(item, "idAwayTeam");
            var homeName = ReadString(item, "strHomeTeam");
            var awayName = ReadString(item, "strAwayTeam");
            var isTeamEvent = homeId is not null && awayId is not null &&
                              !string.IsNullOrWhiteSpace(homeName) && !string.IsNullOrWhiteSpace(awayName);

            string? homeKey = null;
            string? awayKey = null;
            if (isTeamEvent)
            {
                homeKey = $"tsdb:team:{homeId}";
                awayKey = $"tsdb:team:{awayId}";
                if (!teams.ContainsKey(homeKey))
                    teams[homeKey] = new ExternalTeam(homeKey, homeName!, null, ReadString(item, "strHomeTeamBadge"), ReadString(item, "strCountry"));
                if (!teams.ContainsKey(awayKey))
                    teams[awayKey] = new ExternalTeam(awayKey, awayName!, null, ReadString(item, "strAwayTeamBadge"), ReadString(item, "strCountry"));
            }

            var (homeScore, awayScore) = ReadScore(item);
            var fixtureKey = $"tsdb:event:{eventId}";
            fixtures[fixtureKey] = new ExternalFixture(
                fixtureKey,
                competitionKey,
                homeKey,
                awayKey,
                scheduled.Value,
                MapStatus(ReadString(item, "strStatus"), ReadString(item, "strPostponed")),
                homeScore,
                awayScore,
                isTeamEvent ? null : eventName,
                ReadString(item, "strVenue"));
        }
    }

    private static string MapStatus(string? status, string? postponed)
    {
        if (string.Equals(postponed, "yes", StringComparison.OrdinalIgnoreCase)) return FixtureStatus.Postponed;
        return status?.ToUpperInvariant() switch
        {
            "FT" or "AET" or "PEN" or "MATCH FINISHED" => FixtureStatus.Finished,
            "HT" or "HALF TIME" => FixtureStatus.HalfTime,
            "LIVE" or "1H" or "2H" or "IN PLAY" => FixtureStatus.Live,
            "PST" or "POSTP" => FixtureStatus.Postponed,
            "CANC" or "CANCELLED" => FixtureStatus.Cancelled,
            "ABD" or "SUSP" => FixtureStatus.Suspended,
            _ => FixtureStatus.Scheduled
        };
    }

    private static (int? Home, int? Away) ReadScore(JsonElement item) =>
        (ReadInt(item, "intHomeScore"), ReadInt(item, "intAwayScore"));

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : element.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.String &&
              int.TryParse(value.GetString(), CultureInfo.InvariantCulture, out number)
                ? number
                : null;

    private static DateTime? ReadDate(JsonElement item)
    {
        var timestamp = ReadString(item, "strTimestamp");
        if (DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return parsed.UtcDateTime;

        var date = ReadString(item, "dateEvent");
        var time = ReadString(item, "strTime");
        if (string.IsNullOrWhiteSpace(date)) return null;
        var combined = string.IsNullOrWhiteSpace(time) ? date : $"{date}T{time}";
        return DateTimeOffset.TryParse(combined, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
            ? parsed.UtcDateTime
            : null;
    }
}
