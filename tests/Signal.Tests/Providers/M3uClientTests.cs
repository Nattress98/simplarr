using System.Net;
using Signal.Api.Services.Providers;

namespace Signal.Tests.Providers;

public sealed class M3uClientTests
{
    [Fact]
    public async Task DownloadsAndParsesPlaylist()
    {
        using var http = new HttpClient(new StubHandler("#EXTM3U\n#EXTINF:-1,Test\nhttps://stream.example/test"));
        var channels = await new M3uClient(http).GetChannelsAsync(new Uri("https://iptv.example/playlist"));
        Assert.Equal("Test", Assert.Single(channels).OriginalName);
    }

    [Fact]
    public async Task RequestsExtendedAttributesForBareXtreamM3uUrls()
    {
        using var handler = new StubHandler("#EXTM3U\n#EXTINF:-1,Test\nhttps://stream.example/test");
        using var http = new HttpClient(handler);
        await new M3uClient(http).GetChannelsAsync(new Uri("https://panel.example/get.php?username=u&password=p&type=m3u&output=mpegts"));
        Assert.Contains("type=m3u_plus", handler.RequestUri?.Query);
    }

    [Fact]
    public async Task LeavesOtherPlaylistUrlsUnchanged()
    {
        using var handler = new StubHandler("#EXTM3U\n#EXTINF:-1,Test\nhttps://stream.example/test");
        using var http = new HttpClient(handler);
        await new M3uClient(http).GetChannelsAsync(new Uri("https://iptv.example/playlist.m3u?type=m3u_plus"));
        Assert.Equal("type=m3u_plus", handler.RequestUri?.Query.TrimStart('?'));
        await new M3uClient(http).GetChannelsAsync(new Uri("https://iptv.example/playlist.m3u"));
        Assert.Equal("https://iptv.example/playlist.m3u", handler.RequestUri?.ToString());
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
