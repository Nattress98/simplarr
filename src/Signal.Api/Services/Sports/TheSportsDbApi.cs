using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private readonly object _rateLimitLock = new();
    private readonly Queue<DateTime> _requestTimestamps = new();
    private DateTime _lastRequestAtUtc = DateTime.MinValue;
    private DateTime _rateLimitedUntilUtc = DateTime.MinValue;
    private static readonly Regex SessionTimePattern = new(
        @"\b(?<label>[A-Za-z][A-Za-z ]{0,30}Session)\s*\(\s*(?<hour>\d{1,2}):?(?<minute>\d{2})\s*(?<zone>GMT|UTC|BST|CET|CEST)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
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

        // Serialise all TheSportsDB requests to respect the free API rate limit.
        // Sports come before extra soccer leagues, and today comes before older
        // days, so darts/golf and today's fixtures arrive first even if the
        // supplemental API rate limits us part-way through the window.
        var today = DateTime.UtcNow.Date;
        var dates = new List<DateTime>();
        for (var date = fromUtc.Date; date < toUtc.Date; date = date.AddDays(1))
            dates.Add(date);
        dates.Sort((left, right) =>
        {
            var leftPast = left < today ? 1 : 0;
            var rightPast = right < today ? 1 : 0;
            var byPast = leftPast.CompareTo(rightPast);
            if (byPast != 0) return byPast;
            return left < today
                ? right.CompareTo(left)
                : left.CompareTo(right);
        });

        var requests = new List<(DateTime Date, string? Sport, string? League)>();
        foreach (var date in dates)
        {
            foreach (var sport in _options.TheSportsDbSports.Where(value => !string.IsNullOrWhiteSpace(value)))
                requests.Add((date, sport, null));
            foreach (var league in _options.TheSportsDbLeagues.Where(value => !string.IsNullOrWhiteSpace(value)))
                requests.Add((date, null, league));
        }

        var maxRateLimitPauses = Math.Max(0, _options.TheSportsDbMaxRateLimitPauses);
        var rateLimitPauses = 0;
        for (var index = 0; index < requests.Count;)
        {
            if (DateTime.UtcNow < _rateLimitedUntilUtc)
            {
                // A previous sync exhausted its pause budget and left a cooldown
                // in place. Skip quickly instead of hammering a blocked endpoint.
                logger.LogInformation(
                    "TheSportsDB is rate limited until {Until:o}; skipping requests for this sync.",
                    _rateLimitedUntilUtc);
                break;
            }

            var request = requests[index];
            var outcome = await FetchDayAsync(request.Date, request.Sport, request.League, cancellationToken);
            if (outcome.RateLimitDelay is { } rateLimitDelay)
            {
                var cooldown = rateLimitDelay < TimeSpan.Zero ? TimeSpan.Zero : rateLimitDelay;
                _rateLimitedUntilUtc = DateTime.UtcNow + cooldown;
                if (rateLimitPauses >= maxRateLimitPauses)
                {
                    logger.LogInformation(
                        "TheSportsDB rate limit pause budget exhausted; keeping partial results and skipping the remaining requests.");
                    break;
                }

                rateLimitPauses++;
                await Task.Delay(cooldown, cancellationToken);
                _rateLimitedUntilUtc = DateTime.MinValue;
                continue;
            }

            index++;
            if (outcome.Document is not { } doc) continue;
            using (doc)
                Parse(doc.RootElement, competitions, teams, fixtures);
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
        // Spread requests evenly instead of firing the whole minute's allowance
        // in one burst; TheSportsDB's Cloudflare rule rejects bursts even when
        // the per-minute count is under the documented limit.
        var spacing = TimeSpan.FromSeconds(60.0 / limit);
        while (true)
        {
            TimeSpan wait;
            lock (_rateLimitLock)
            {
                var now = DateTime.UtcNow;
                if (_lastRequestAtUtc != DateTime.MinValue && now - _lastRequestAtUtc < spacing)
                {
                    wait = spacing - (now - _lastRequestAtUtc);
                }
                else
                {
                    while (_requestTimestamps.Count > 0 && now - _requestTimestamps.Peek() >= window)
                        _requestTimestamps.Dequeue();
                    if (_requestTimestamps.Count < limit)
                    {
                        _requestTimestamps.Enqueue(now);
                        _lastRequestAtUtc = now;
                        return;
                    }
                    wait = window - (now - _requestTimestamps.Peek());
                }
            }
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private async Task<FetchOutcome> FetchDayAsync(
        DateTime date,
        string? sport,
        string? league,
        CancellationToken cancellationToken)
    {
        await _rateLimitGate.WaitAsync(cancellationToken);
        try
        {
            const int maxAttempts = 3;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                await WaitForRateLimitAsync(cancellationToken);
                var baseUrl = _options.TheSportsDbBaseUrl.TrimEnd('/');
                var key = Uri.EscapeDataString(_options.TheSportsDbApiKey);
                var query = $"d={date:yyyy-MM-dd}";
                if (!string.IsNullOrWhiteSpace(sport)) query += $"&s={Uri.EscapeDataString(sport)}";
                else if (!string.IsNullOrWhiteSpace(league)) query += $"&l={Uri.EscapeDataString(league)}";
                var url = $"{baseUrl}/api/v1/json/{key}/eventsday.php?{query}";
                // Never log the URL with the API key in it.
                var safeUrl = $"eventsday.php?{query}";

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
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var delay = RetryDelay(response, attempt);
                        logger.LogWarning(
                            "TheSportsDB returned 429 for {Url}; pausing TheSportsDB requests for {Delay}s.",
                            safeUrl, (int)delay.TotalSeconds);
                        return new FetchOutcome(null, delay);
                    }

                    if (IsTransient(response.StatusCode) && attempt < maxAttempts)
                    {
                        var delay = RetryDelay(response, attempt);
                        logger.LogWarning(
                            "TheSportsDB returned {Status} for {Url}; retrying in {Delay}s (attempt {Attempt}/{Max}).",
                            (int)response.StatusCode, safeUrl, (int)delay.TotalSeconds, attempt, maxAttempts);
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        // The supplement is optional, so one bad day must not discard
                        // the rest of the snapshot.
                        logger.LogWarning(
                            "TheSportsDB returned {Status} for {Url}; skipping that request.",
                            (int)response.StatusCode, safeUrl);
                        return new FetchOutcome(JsonDocument.Parse("""{"events":null}"""), null);
                    }

                    try
                    {
                        var document = await JsonDocument.ParseAsync(
                            await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                        return new FetchOutcome(document, null);
                    }
                    catch (JsonException exception)
                    {
                        logger.LogWarning(exception, "TheSportsDB returned an invalid payload for {Url}; skipping that request.", safeUrl);
                        return new FetchOutcome(JsonDocument.Parse("""{"events":null}"""), null);
                    }
                }
            }

            return new FetchOutcome(JsonDocument.Parse("""{"events":null}"""), null);
        }
        finally
        {
            _rateLimitGate.Release();
        }
    }

    private readonly record struct FetchOutcome(JsonDocument? Document, TimeSpan? RateLimitDelay);

    private static bool IsTransient(HttpStatusCode status) => (int)status >= 500;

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
            var scheduled = ReadSchedule(item);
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
                scheduled.Value.ScheduledAtUtc,
                MapStatus(ReadString(item, "strStatus"), ReadString(item, "strPostponed")),
                homeScore,
                awayScore,
                isTeamEvent ? null : eventName,
                ReadString(item, "strVenue"),
                scheduled.Value.HasExactStartTime,
                scheduled.Value.Sessions);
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

    private static (DateTime ScheduledAtUtc, bool HasExactStartTime, IReadOnlyList<ExternalFixtureSession>? Sessions)? ReadSchedule(JsonElement item)
    {
        var timestamp = ReadString(item, "strTimestamp");
        var date = ReadString(item, "dateEvent");
        var time = ReadString(item, "strTime");

        // TheSportsDB uses midnight when it only knows the event date (common
        // for darts and golf), so a 00:00:00 time is treated as date-only.
        if (!string.IsNullOrWhiteSpace(timestamp) &&
            DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTimestamp))
        {
            var hasExactTime = HasNonMidnightTime(time) || parsedTimestamp.TimeOfDay != TimeSpan.Zero;
            if (!hasExactTime)
            {
                // Darts events are day/session records, so keep the fixture
                // date-only for broadcast matching while exposing every session
                // start for display instead of a misleading 00:00.
                var sessions = ReadSessions(
                    string.IsNullOrWhiteSpace(date) ? parsedTimestamp.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date,
                    ReadString(item, "strResult"));
                if (sessions.Count > 0)
                    return (sessions.Min(session => session.StartUtc), false, sessions);
            }
            return (parsedTimestamp.UtcDateTime, hasExactTime, null);
        }

        if (string.IsNullOrWhiteSpace(date)) return null;
        var hasExactTimeFromTime = HasNonMidnightTime(time);
        if (!hasExactTimeFromTime)
        {
            var fallbackSessions = ReadSessions(date, ReadString(item, "strResult"));
            if (fallbackSessions.Count > 0)
                return (fallbackSessions.Min(session => session.StartUtc), false, fallbackSessions);
        }
        var combined = hasExactTimeFromTime ? $"{date}T{time}" : date;
        return DateTimeOffset.TryParse(combined, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate)
            ? (parsedDate.UtcDateTime, hasExactTimeFromTime, null)
            : null;
    }

    /// <summary>
    /// Extracts every session from a TheSportsDB schedule such as
    /// "Afternoon Session (1230 GMT) … Evening Session (1900 GMT)". Providers
    /// only state session starts, so each session's end is inferred from the
    /// next session's start; the final session has no known end.
    /// </summary>
    private static IReadOnlyList<ExternalFixtureSession> ReadSessions(string? date, string? schedule)
    {
        if (string.IsNullOrWhiteSpace(date) || string.IsNullOrWhiteSpace(schedule)) return [];
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return [];

        var sessions = new List<ExternalFixtureSession>();
        foreach (Match match in SessionTimePattern.Matches(schedule))
        {
            if (!int.TryParse(match.Groups["hour"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) ||
                !int.TryParse(match.Groups["minute"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minute) ||
                hour > 23 || minute > 59)
                continue;

            var offsetHours = match.Groups["zone"].Value.ToUpperInvariant() switch
            {
                "BST" or "CET" => 1,
                "CEST" => 2,
                _ => 0
            };
            // TheSportsDB's session labels are local times; convert to UTC.
            var label = match.Groups["label"].Value.Trim();
            var startUtc = day.AddHours(hour - offsetHours).AddMinutes(minute);
            sessions.Add(new ExternalFixtureSession(label, startUtc, null));
        }

        // Infer each session's end from the next session's start.
        for (var index = 0; index < sessions.Count - 1; index++)
            sessions[index] = sessions[index] with { EndUtc = sessions[index + 1].StartUtc };

        return sessions;
    }

    private static bool HasNonMidnightTime(string? time) =>
        TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var value) &&
        value > TimeSpan.Zero && value < TimeSpan.FromDays(1);
}
