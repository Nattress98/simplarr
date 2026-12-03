using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Signal.Api.Models.Sports;

namespace Signal.Api.Services.Sports;

/// <summary>
/// Fixture provider backed by football-data.org v4. A single matches request is
/// made for the configured date window; competition and team records are
/// de-duplicated from the inline match payload to minimise API quota usage.
/// </summary>
public sealed class FootballDataApi(
    IHttpClientFactory httpClientFactory,
    IOptions<SportsOptions> options,
    ILogger<FootballDataApi> logger) : ISportsDataProvider
{
    private static readonly Dictionary<string, (string Country, string Region)> Areas = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PL"] = ("England", "Europe"),
        ["ELC"] = ("England", "Europe"),
        ["CL"] = ("Europe", "Europe"),
        ["EL"] = ("Europe", "Europe"),
        ["EC"] = ("Europe", "Europe"),
        ["WC"] = ("International", "International"),
        ["PD"] = ("Spain", "Europe"),
        ["SA"] = ("Italy", "Europe"),
        ["BL1"] = ("Germany", "Europe"),
        ["FL1"] = ("France", "Europe"),
        ["DED"] = ("Netherlands", "Europe"),
        ["PPL"] = ("Portugal", "Europe"),
        ["BSA"] = ("Brazil", "South America"),
        ["CLI"] = ("Chile", "South America"),
        ["MLS"] = ("United States", "North America"),
        ["MX"] = ("Mexico", "North America"),
        ["JPL"] = ("Japan", "Asia"),
    };

    private readonly SportsOptions _options = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.FootballDataApiKey);

    public async Task<SportsDataSnapshot> GetSnapshotAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return SportsDataSnapshot.Empty;
        if (toUtc <= fromUtc) return SportsDataSnapshot.Empty;

        var baseUrl = _options.FootballDataBaseUrl.TrimEnd('/');
        var url = $"{baseUrl}/v4/matches?dateFrom={fromUtc:yyyy-MM-dd}&dateTo={toUtc:yyyy-MM-dd}";
        var client = httpClientFactory.CreateClient("sports");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("X-Auth-Token", _options.FootballDataApiKey);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new SportsProviderException("The football data provider could not be reached.", exception);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new SportsProviderException("The football data provider rate limit was reached. Try again later.");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new SportsProviderException("The football data provider rejected the configured API key.");
            if (!response.IsSuccessStatusCode)
                throw new SportsProviderException($"The football data provider returned {(int)response.StatusCode}.");

            try
            {
                using var document = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                return Parse(document.RootElement);
            }
            catch (JsonException exception)
            {
                logger.LogWarning(exception, "Football data provider returned an invalid payload.");
                throw new SportsProviderException("The football data provider returned an invalid response.", exception);
            }
        }
    }

    private static SportsDataSnapshot Parse(JsonElement root)
    {
        if (!root.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Array)
            return SportsDataSnapshot.Empty;

        var competitions = new Dictionary<string, ExternalCompetition>(StringComparer.Ordinal);
        var teams = new Dictionary<string, ExternalTeam>(StringComparer.Ordinal);
        var fixtures = new List<ExternalFixture>();

        foreach (var match in matches.EnumerateArray())
        {
            if (!match.TryGetProperty("competition", out var competition) ||
                !match.TryGetProperty("homeTeam", out var home) ||
                !match.TryGetProperty("awayTeam", out var away))
                continue;

            var externalId = ReadId(match, "id");
            var homeId = ReadId(home, "id");
            var awayId = ReadId(away, "id");
            var scheduled = ReadDate(match, "utcDate");
            if (externalId is null || homeId is null || awayId is null || scheduled is null)
                continue;

            var competitionId = ReadId(competition, "id");
            var competitionName = ReadString(competition, "name");
            if (competitionId is null || string.IsNullOrWhiteSpace(competitionName))
                continue;

            var competitionKey = $"fd:{competitionId}";
            if (!competitions.ContainsKey(competitionKey))
            {
                var code = ReadString(competition, "code");
                var area = code is not null && Areas.TryGetValue(code, out var known)
                    ? known
                    : (Country: (string?)null, Region: (string?)null);
                competitions[competitionKey] = new ExternalCompetition(
                    competitionKey,
                    competitionName,
                    code,
                    area.Country,
                    area.Region,
                    ReadString(competition, "emblem"));
            }

            var homeKey = $"fd:{homeId}";
            if (!teams.ContainsKey(homeKey))
                teams[homeKey] = ToTeam(homeKey, home);
            var awayKey = $"fd:{awayId}";
            if (!teams.ContainsKey(awayKey))
                teams[awayKey] = ToTeam(awayKey, away);

            var (homeScore, awayScore) = ReadScore(match);
            fixtures.Add(new ExternalFixture(
                $"fd:{externalId}",
                competitionKey,
                homeKey,
                awayKey,
                scheduled.Value,
                FixtureStatus.FromProvider(ReadString(match, "status")),
                homeScore,
                awayScore));
        }

        return new SportsDataSnapshot(competitions.Values.ToArray(), teams.Values.ToArray(), fixtures);
    }

    private static ExternalTeam ToTeam(string key, JsonElement team) => new(
        key,
        ReadString(team, "name") ?? "Unknown team",
        ReadString(team, "shortName"),
        ReadString(team, "crest"),
        null);

    private static (int? Home, int? Away) ReadScore(JsonElement match)
    {
        if (!match.TryGetProperty("score", out var score) ||
            !score.TryGetProperty("fullTime", out var fullTime))
            return (null, null);
        return (ReadInt(fullTime, "home"), ReadInt(fullTime, "away"));
    }

    private static string? ReadId(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number => value.GetInt64().ToString(CultureInfo.InvariantCulture),
                JsonValueKind.String => value.GetString(),
                _ => null
            }
            : null;

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static DateTime? ReadDate(JsonElement element, string name) =>
        ReadString(element, name) is { } raw &&
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.UtcDateTime
            : null;
}
