using Signal.Api.Models;

namespace Signal.Api.Services.Providers;

/// <summary>Downloads and parses a provider playlist without persisting its credential-bearing URL.</summary>
public sealed class M3uClient(HttpClient httpClient)
{
    public async Task<Uri?> GetGuideUriAsync(Uri playlistUri, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, playlistUri);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var header = await reader.ReadLineAsync(cancellationToken);
        return M3uParser.ParseGuideUri(header);
    }

    public async Task<IReadOnlyList<ProviderChannel>> GetChannelsAsync(Uri playlistUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlistUri);
        using var response = await httpClient.GetAsync(WithExtendedAttributes(playlistUri), cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var channels = M3uParser.Parse(reader);
        if (channels.Count == 0) throw new InvalidDataException("The provider response did not contain any M3U channel entries.");
        return channels;
    }

    /// <summary>
    /// Xtream-style panels serve a bare playlist for type=m3u and the same playlist with
    /// tvg-id/tvg-name/tvg-logo/group-title metadata for type=m3u_plus. Request the richer
    /// variant when offered so categories, logos and group-based VOD detection work.
    /// </summary>
    internal static Uri WithExtendedAttributes(Uri playlistUri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(playlistUri.Query);
        if (!string.Equals(query["type"], "m3u", StringComparison.OrdinalIgnoreCase)) return playlistUri;
        query["type"] = "m3u_plus";
        return new UriBuilder(playlistUri) { Query = query.ToString() }.Uri;
    }
}
