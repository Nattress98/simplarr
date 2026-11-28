using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Signal.Api.Models;

namespace Signal.Api.Services.Providers;

public sealed class XtreamClient(HttpClient httpClient, Uri server, string username, string password)
{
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
