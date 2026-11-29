using System.Net;
using System.Text;
using Signal.Api.Services.Providers;

namespace Signal.Tests.Providers;

public sealed class XtreamClientTests
{
    [Fact]
    public async Task FetchesAndMapsCategoriesAndLiveStreams()
    {
        var handler = new StubHandler(request => request.RequestUri!.Query.Contains("get_live_categories", StringComparison.Ordinal)
            ? "[{\"category_id\":4,\"category_name\":\"Sports\"}]"
            : "[{\"stream_id\":12,\"name\":\"Sports HD\",\"category_id\":4,\"epg_channel_id\":\"sports.uk\",\"container_extension\":\"m3u8\"}]");
        var client = new XtreamClient(new HttpClient(handler), new Uri("https://iptv.example/"), "user", "secret");
        var channel = Assert.Single(await client.GetLiveChannelsAsync());
        Assert.Equal("Sports", channel.Category);
        Assert.Equal("sports.uk", channel.EpgChannelId);
        Assert.Equal("m3u8", channel.ContainerExtension);
        Assert.Contains("/live/user/secret/12.m3u8", channel.StreamUrl);
    }

    [Fact]
    public async Task FetchesShortGuideAndParsesProviderTimestamps()
    {
        var now = DateTimeOffset.UtcNow;
        var handler = new StubHandler(request =>
        {
            Assert.Contains("action=get_short_epg", request.RequestUri!.Query);
            Assert.Contains("stream_id=12", request.RequestUri.Query);
            var start = now.AddMinutes(-15).ToUnixTimeSeconds();
            var stop = now.AddMinutes(45).ToUnixTimeSeconds();
            return $"{{\"epg_listings\":[{{\"title\":\"Match centre\",\"description\":\"Live coverage\",\"start_timestamp\":\"{start}\",\"stop_timestamp\":\"{stop}\"}}]}}";
        });
        var client = new XtreamClient(new HttpClient(handler), new Uri("https://iptv.example/"), "user", "secret");
        var program = Assert.Single(await client.GetShortEpgAsync("12"));
        Assert.Equal("Match centre", program.Title);
        Assert.Equal("Live coverage", program.Description);
        Assert.True(program.IsNow);
    }

    [Fact]
    public async Task DecodesBase64ShortGuideText()
    {
        var now = DateTimeOffset.UtcNow;
        var handler = new StubHandler(_ =>
        {
            var start = now.AddMinutes(-15).ToUnixTimeSeconds();
            var stop = now.AddMinutes(45).ToUnixTimeSeconds();
            var title = Convert.ToBase64String(Encoding.UTF8.GetBytes("Sky Sports Main Event"));
            var description = Convert.ToBase64String(Encoding.UTF8.GetBytes("Live coverage from the UK"));
            return $"{{\"epg_listings\":[{{\"title\":\"{title}\",\"description\":\"{description}\",\"start_timestamp\":\"{start}\",\"stop_timestamp\":\"{stop}\"}}]}}";
        });
        var client = new XtreamClient(new HttpClient(handler), new Uri("https://iptv.example/"), "user", "secret");
        var program = Assert.Single(await client.GetShortEpgAsync("12"));
        Assert.Equal("Sky Sports Main Event", program.Title);
        Assert.Equal("Live coverage from the UK", program.Description);
    }

    [Fact]
    public async Task KeepsPlainShortGuideText()
    {
        var now = DateTimeOffset.UtcNow;
        var handler = new StubHandler(_ =>
        {
            var start = now.AddMinutes(-15).ToUnixTimeSeconds();
            var stop = now.AddMinutes(45).ToUnixTimeSeconds();
            return $"{{\"epg_listings\":[{{\"title\":\"TBA\",\"description\":\"Schedule to follow\",\"start_timestamp\":\"{start}\",\"stop_timestamp\":\"{stop}\"}}]}}";
        });
        var client = new XtreamClient(new HttpClient(handler), new Uri("https://iptv.example/"), "user", "secret");
        var program = Assert.Single(await client.GetShortEpgAsync("12"));
        Assert.Equal("TBA", program.Title);
        Assert.Equal("Schedule to follow", program.Description);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response(request)) });
    }
}
