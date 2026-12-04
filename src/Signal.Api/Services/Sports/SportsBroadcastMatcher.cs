using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Signal.Api.Models;
using Signal.Api.Models.Sports;

namespace Signal.Api.Services.Sports;

/// <summary>A programme on a specific IPTV channel.</summary>
public sealed record ChannelProgramme(LiveChannel Channel, EpgProgram Programme);

/// <summary>A scored candidate broadcast for a fixture.</summary>
public sealed record BroadcastMatch(LiveChannel Channel, EpgProgram Programme, int Confidence);

/// <summary>
/// Normalises club names so that provider variations such as "FC", "AFC" and
/// accented characters do not prevent a match.
/// </summary>
public static class TeamNameMatcher
{
    private static readonly HashSet<string> NoiseTokens = new(StringComparer.Ordinal)
    {
        "fc", "afc", "cf", "sc", "cd", "ac", "as", "ss", "sv", "sk", "fk", "if", "bk",
        "club", "football", "futebol", "calcio", "the", "de"
    };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(character is '&' ? " and " : char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ');
        }
        var tokens = builder.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token == "utd" ? "united" : token)
            .Where(token => !NoiseTokens.Contains(token))
            .ToArray();
        return tokens.Length == 0 ? builder.ToString().Trim() : string.Join(' ', tokens);
    }

    /// <summary>True when any supplied name appears as a whole phrase in the text.</summary>
    public static bool ContainsAny(string normalizedText, IEnumerable<string?> names)
    {
        if (string.IsNullOrWhiteSpace(normalizedText)) return false;
        var padded = $" {normalizedText} ";
        foreach (var name in names)
        {
            var normalized = Normalize(name);
            if (normalized.Length < 4) continue;
            if (padded.Contains($" {normalized} ", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}

/// <summary>
/// Scores EPG programmes against a fixture using the approved weighting:
/// home team 30, away team 30, timing 20, competition 10, sport context 10.
/// Non-team events use the event name (50) and venue (10) instead of teams.
/// </summary>
public sealed class SportsBroadcastMatcher(IOptions<SportsOptions> options)
{
    private static readonly string[] FootballKeywords =
    [
        "football", "soccer", "live", "match", "vs", "versus", "kick off", "kickoff",
        "sport", "deport", "esport", "premier league", "champions league", "europa league",
        "la liga", "serie a", "bundesliga", "ligue 1", "world cup"
    ];

    private static readonly string[] GolfKeywords =
    [
        "golf", "pga", "dp world", "european tour", "ryder cup", "open championship",
        "lpga", "tour championship", "round 1", "round 2", "round 3", "round 4"
    ];

    private static readonly string[] MotorsportKeywords =
    [
        "formula 1", "formula one", "f1", "motorsport", "grand prix", "qualifying",
        "practice", "sprint", "race", "motogp", "nascar", "indycar"
    ];

    public IReadOnlyList<BroadcastMatch> Match(
        Fixture fixture,
        Competition competition,
        Team? homeTeam,
        Team? awayTeam,
        IEnumerable<ChannelProgramme> programmes)
    {
        var kickoff = fixture.ScheduledAtUtc;
        var best = new Dictionary<int, BroadcastMatch>();

        foreach (var candidate in programmes)
        {
            var programme = candidate.Programme;
            if (programme.StartUtc == default || programme.StopUtc <= programme.StartUtc) continue;

            var timing = ScoreTiming(kickoff, programme.StartUtc.UtcDateTime);
            if (timing == 0) continue;

            var text = TeamNameMatcher.Normalize($"{programme.Title} {programme.Description}");
            var home = homeTeam is not null && TeamNameMatcher.ContainsAny(text, [homeTeam.Name, homeTeam.ShortName]) ? 30 : 0;
            var away = awayTeam is not null && TeamNameMatcher.ContainsAny(text, [awayTeam.Name, awayTeam.ShortName]) ? 30 : 0;
            var eventName = fixture.Name is not null ? ScoreEventName(text, fixture.Name) : 0;
            var venue = fixture.Venue is not null && TeamNameMatcher.ContainsAny(text, [fixture.Venue]) ? 10 : 0;
            var competitionScore = ScoreCompetition(text, competition) ? 10 : 0;
            var context = ScoreSportContext(text, competition, candidate.Channel) ? 10 : 0;

            var confidence = home + away + eventName + venue + timing + competitionScore + context;
            if (confidence < options.Value.ProvisionalMatchThreshold) continue;

            if (!best.TryGetValue(candidate.Channel.Id, out var existing) || confidence > existing.Confidence)
                best[candidate.Channel.Id] = new BroadcastMatch(candidate.Channel, programme, confidence);
        }

        return best.Values
            .OrderByDescending(match => match.Confidence)
            .ThenBy(match => match.Channel.Name)
            .ToArray();
    }

    private static int ScoreTiming(DateTime kickoff, DateTime programmeStart)
    {
        var minutes = Math.Abs((programmeStart - kickoff).TotalMinutes);
        return minutes switch
        {
            <= 15 => 20,
            <= 60 => 15,
            <= 180 => 8,
            _ => 0
        };
    }

    private static bool ScoreCompetition(string normalizedText, Competition competition)
    {
        if (string.IsNullOrWhiteSpace(normalizedText)) return false;
        var names = new List<string?> { competition.Name, competition.Code };
        if (competition.Name.StartsWith("UEFA ", StringComparison.OrdinalIgnoreCase)) names.Add(competition.Name[5..]);
        if (competition.Name.StartsWith("FIFA ", StringComparison.OrdinalIgnoreCase)) names.Add(competition.Name[5..]);
        return TeamNameMatcher.ContainsAny(normalizedText, names);
    }

    private static int ScoreEventName(string normalizedText, string name)
    {
        var normalized = TeamNameMatcher.Normalize(name);
        if (normalized.Length < 4) return 0;
        if ($" {normalizedText} ".Contains($" {normalized} ", StringComparison.Ordinal)) return 50;

        // EPG titles often abbreviate long event names, so also accept a strong
        // overlap of significant tokens (for example "Abu Dhabi Grand Prix").
        var tokens = normalized
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length >= 3)
            .ToArray();
        if (tokens.Length == 0) return 0;
        var hits = tokens.Count(token => normalizedText.Contains(token, StringComparison.Ordinal));
        return hits >= Math.Max(2, (int)Math.Ceiling(tokens.Length * 0.6)) ? 50 : 0;
    }

    private static bool ScoreSportContext(string normalizedText, Competition competition, LiveChannel channel)
    {
        var keywords = competition.Sport.ToUpperInvariant() switch
        {
            "GOLF" => GolfKeywords,
            "MOTORSPORT" => MotorsportKeywords,
            _ => FootballKeywords
        };
        var channelText = TeamNameMatcher.Normalize($"{channel.Category} {channel.Name} {channel.OriginalName}");
        var combined = $"{normalizedText} {channelText}";
        return keywords.Any(keyword => combined.Contains(keyword, StringComparison.Ordinal));
    }
}
