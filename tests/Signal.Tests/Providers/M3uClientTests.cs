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

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
