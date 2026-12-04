using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Signal.Api.Models;

namespace Signal.Api.Services.Providers;

public static partial class XmlTvParser
{
    [GeneratedRegex(@" ([+-]\d{2})(\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex CompactOffset();

    public static async Task<IReadOnlyList<EpgProgram>> ParseAsync(
        Stream xml,
        string? channelId = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? untilUtc = null,
        IReadOnlySet<string>? channelIds = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var current = now ?? DateTimeOffset.UtcNow;
        var windowStart = (fromUtc ?? current.AddHours(-2)).UtcDateTime;
        var windowEnd = (untilUtc ?? current.AddHours(24)).UtcDateTime;
        // XMLTV files commonly declare an external DTD. Ignore it instead of
        // resolving it: the document is parsed as plain XML and no external
        // entity can be fetched.
        var settings = new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true };
        using var reader = XmlReader.Create(xml, settings);
        var programs = new List<EpgProgram>();
        while (await reader.ReadAsync())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "programme") continue;
            var id = reader.GetAttribute("channel");
            var start = ParseTime(reader.GetAttribute("start"));
            var stop = ParseTime(reader.GetAttribute("stop"));
            if (id is null
                || (channelId is not null && !StringComparer.Ordinal.Equals(id, channelId))
                || (channelIds is not null && !channelIds.Contains(id))
                || start is null
                || stop is null
                || stop.Value.UtcDateTime <= windowStart
                || start.Value.UtcDateTime >= windowEnd)
            {
                // Do not call Skip() here: it positions the reader on the next
                // sibling, and the loop's ReadAsync would then step past that
                // sibling's start element and lose a programme.
                continue;
            }

            XElement programme;
            using (var subtree = reader.ReadSubtree())
                programme = await XElement.LoadAsync(subtree, LoadOptions.None, cancellationToken);
            var title = programme.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value;
            var description = programme.Elements().FirstOrDefault(element => element.Name.LocalName == "desc")?.Value;
            programs.Add(new EpgProgram(id, string.IsNullOrWhiteSpace(title) ? "Untitled programme" : title.Trim(), string.IsNullOrWhiteSpace(description) ? null : description.Trim(), start.Value, stop.Value, start <= current && stop > current));
        }
        return programs.OrderBy(program => program.StartUtc).ToArray();
    }

    private static DateTimeOffset? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = CompactOffset().Replace(value.Trim(), "$1:$2");
        if (DateTimeOffset.TryParseExact(normalized, ["yyyyMMddHHmmss zzz", "yyyyMMddHHmmsszzz"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var exact)) return exact.ToUniversalTime();
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.ToUniversalTime() : null;
    }
}
