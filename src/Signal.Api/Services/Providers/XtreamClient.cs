using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Signal.Api.Models;

namespace Signal.Api.Services.Providers;

public sealed class XtreamClient(HttpClient httpClient, Uri server, string username, string password)
{
    public async Task<IReadOnlyList<EpgProgram>> GetShortEpgAsync(string streamId, CancellationToken cancellationToken = default)
    {
        var root = server.ToString().TrimEnd('/') + "/";
        var query = $"username={Uri.EscapeDataString(username)}&password={Uri.EscapeDataString(password)}&action=get_short_epg&stream_id={Uri.EscapeDataString(streamId)}&limit=24";
        using var response = await httpClient.GetAsync(new Uri(root + "player_api.php?" + query), cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (!json.RootElement.TryGetProperty("epg_listings", out var listings) || listings.ValueKind != JsonValueKind.Array) return [];
        var now = DateTimeOffset.UtcNow;
        return listings.EnumerateArray().Select(item =>
        {
            var start = ReadDate(item, "start_timestamp", "start");
            var stop = ReadDate(item, "stop_timestamp", "end");
            var title = ReadText(item, "title");
            var description = ReadText(item, "description");
            return new EpgProgram(streamId, string.IsNullOrWhiteSpace(title) ? "Untitled programme" : title, description, start, stop, start <= now && stop > now);
        }).Where(item => item.StopUtc > now.AddHours(-2) && item.StartUtc < now.AddHours(24)).OrderBy(item => item.StartUtc).ToArray();
    }

    private static string? ReadText(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString();
        return text is null ? null : DecodeProviderText(text);
    }

    // Most Xtream servers base64-encode short EPG titles and descriptions. Keep plain
    // text untouched when the value is not valid base64 or does not decode to text.
    private static string DecodeProviderText(string value)
    {
        var compact = string.Concat(value.Where(character => !char.IsWhiteSpace(character)));
        if (compact.Length < 4 || compact.Length % 4 != 0) return value;
        var normalized = compact.Replace('-', '+').Replace('_', '/');
        var buffer = new byte[normalized.Length];
        if (!Convert.TryFromBase64String(normalized, buffer, out var written) || written == 0) return value;
        string decoded;
        try
        {
            decoded = new UTF8Encoding(false, true).GetString(buffer, 0, written);
        }
        catch (DecoderFallbackException)
        {
            return value;
        }
        if (!decoded.Any(char.IsLetterOrDigit)) return value;
        if (decoded.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t')) return value;
        return decoded.Trim();
    }

    private static DateTimeOffset ReadDate(JsonElement item, string timestampName, string dateName)
    {
        if (item.TryGetProperty(timestampName, out var timestamp) && long.TryParse(timestamp.ToString(), out var unix))
            return DateTimeOffset.FromUnixTimeSeconds(unix);
        var raw = ReadText(item, dateName);
        return DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToUniversalTime()
            : DateTimeOffset.UnixEpoch;
    }

    public async Task<IReadOnlyList<ProviderChannel>> GetLiveChannelsAsync(CancellationToken cancellationToken = default)
    {
        var root = server.ToString().TrimEnd('/') + "/";
        var query = $"username={Uri.EscapeDataString(username)}&password={Uri.EscapeDataString(password)}";
        using var categoriesResponse = await httpClient.GetAsync(new Uri(root + "player_api.php?" + query + "&action=get_live_categories"), cancellationToken);
        categoriesResponse.EnsureSuccessStatusCode();
        using var streamsResponse = await httpClient.GetAsync(new Uri(root + "player_api.php?" + query + "&action=get_live_streams"), cancellationToken);
        streamsResponse.EnsureSuccessStatusCode();
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.Converters.Add(new FlexibleStringConverter());
        var categories = await categoriesResponse.Content.ReadFromJsonAsync<List<Category>>(jsonOptions, cancellationToken) ?? [];
        var streams = await streamsResponse.Content.ReadFromJsonAsync<List<Stream>>(jsonOptions, cancellationToken) ?? [];
        var categoryNames = categories.Where(c => c.CategoryId is not null).ToDictionary(c => c.CategoryId!, c => c.CategoryName ?? "", StringComparer.Ordinal);
        return streams.Select(s => new ProviderChannel(
            s.StreamId, s.Name ?? "", s.Name, s.StreamIcon,
            s.CategoryId is not null && categoryNames.TryGetValue(s.CategoryId, out var category) ? category : null,
            null, s.EpgChannelId,
            root + "live/" + Uri.EscapeDataString(username) + "/" + Uri.EscapeDataString(password) + "/" + Uri.EscapeDataString(s.StreamId ?? "") + (string.IsNullOrWhiteSpace(s.ContainerExtension) ? "" : "." + Uri.EscapeDataString(s.ContainerExtension)),
            ContainerExtension: s.ContainerExtension))
            .ToArray();
    }

    private sealed record Category([property: System.Text.Json.Serialization.JsonPropertyName("category_id")] string? CategoryId, [property: System.Text.Json.Serialization.JsonPropertyName("category_name")] string? CategoryName);
    private sealed record Stream([property: System.Text.Json.Serialization.JsonPropertyName("stream_id")] string? StreamId, [property: System.Text.Json.Serialization.JsonPropertyName("name")] string? Name, [property: System.Text.Json.Serialization.JsonPropertyName("stream_icon")] string? StreamIcon, [property: System.Text.Json.Serialization.JsonPropertyName("category_id")] string? CategoryId, [property: System.Text.Json.Serialization.JsonPropertyName("epg_channel_id")] string? EpgChannelId, [property: System.Text.Json.Serialization.JsonPropertyName("container_extension")] string? ContainerExtension);

    private sealed class FlexibleStringConverter : JsonConverter<string?>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Number => reader.GetDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture),
                JsonTokenType.Null => null,
                _ => throw new JsonException("Expected a string or number.")
            };

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
