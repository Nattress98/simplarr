using System.Text.RegularExpressions;
using System.Net;
using Signal.Api.Models;

namespace Signal.Api.Services.Providers;

/// <summary>Parses Extended M3U channel entries without assuming optional metadata exists.</summary>
public static partial class M3uParser
{
    [GeneratedRegex("([\\w-]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s,]*))", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"\b(?:vod|movies?|series|films?|tv ?shows?|sitcoms?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VodLabelRegex();

    public static IReadOnlyList<ProviderChannel> Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var channels = new List<ProviderChannel>();
        Dictionary<string, string>? attributes = null;
        string? name = null;

        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var comma = FindNameSeparator(line);
                var metadata = comma >= 0 ? line[..comma] : line;
                foreach (Match match in AttributeRegex().Matches(metadata))
                    attributes[match.Groups[1].Value] = Decode(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value);
                name = comma >= 0 && comma < line.Length - 1 ? Decode(line[(comma + 1)..].Trim()) : null;
            }
            else if (line.Length > 0 && !line.StartsWith('#') && attributes is not null)
            {
                string? Get(string key) => attributes.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
                var group = Get("group-title");
                if (IsVod(group, line))
                {
                    attributes = null;
                    name = null;
                    continue;
                }
                int? catchupDays = int.TryParse(Get("catchup-days"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedDays) ? parsedDays : null;
                channels.Add(new ProviderChannel(Get("tvg-id"), name ?? Get("tvg-name") ?? Decode(line).Trim(), Get("tvg-name"), Get("tvg-logo"), group, NormalizeLanguage(Get("tvg-language")), Get("tvg-id"), line,
                    Get("tvg-chno"), Get("tvg-country"), Get("catchup"), catchupDays));
                attributes = null;
                name = null;
            }
        }
        return channels;
    }

    public static IReadOnlyList<ProviderChannel> Parse(string playlist) => Parse(new StringReader(playlist));

    public static Uri? ParseGuideUri(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex().Matches(header))
            values[match.Groups[1].Value] = Decode(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value);
        foreach (var key in new[] { "url-tvg", "x-tvg-url", "tvg-url" })
            if (values.TryGetValue(key, out var value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return uri;
        return null;
    }

    private static int FindNameSeparator(string line)
    {
        char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            if (quote != '\0' && line[i] == quote) quote = '\0';
            else if (quote == '\0' && line[i] is '\'' or '"') quote = line[i];
            else if (quote == '\0' && line[i] == ',') return i;
        }
        return -1;
    }

    private static string Decode(string value) => WebUtility.HtmlDecode(value).Trim();

    /// <summary>Detects VOD/series entries so live-only imports can exclude them.</summary>
    private static bool IsVod(string? category, string url)
    {
        if (category is not null && VodLabelRegex().IsMatch(category)) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.AbsolutePath.Length == 0) return false;
        foreach (var segment in parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (VodLabelRegex().IsMatch(segment)) return true;
        return Path.GetExtension(parsed.AbsolutePath) is ".mp4" or ".mkv" or ".avi" or ".mov";
    }

    private static string? NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var decoded = Decode(value).Trim(' ', '.', ',', ';', ':', '-', '_');
        return decoded.Length is > 0 and <= 40 ? ChannelLanguage.Resolve(decoded, null, null) : null;
    }
}
