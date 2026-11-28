using Signal.Api.Services.Providers;

namespace Signal.Tests.Providers;

/// <summary>Opt-in smoke tests. Set provider environment variables to run against your own subscription.</summary>
public sealed class LiveProviderValidationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ValidatesConfiguredM3uProvider()
    {
        var url = Environment.GetEnvironmentVariable("SIGNAL_M3U_URL");
        if (string.IsNullOrWhiteSpace(url)) { output.WriteLine("Live M3U validation not run: set SIGNAL_M3U_URL to enable it."); return; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        var channels = await new M3uClient(http).GetChannelsAsync(new Uri(url));
        Assert.NotEmpty(channels);
    }

    [Fact]
    public async Task ValidatesConfiguredXtreamProvider()
    {
        var server = Environment.GetEnvironmentVariable("SIGNAL_XTREAM_URL");
        var user = Environment.GetEnvironmentVariable("SIGNAL_XTREAM_USERNAME");
        var password = Environment.GetEnvironmentVariable("SIGNAL_XTREAM_PASSWORD");
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password))
        { output.WriteLine("Live Xtream validation not run: set SIGNAL_XTREAM_URL, SIGNAL_XTREAM_USERNAME, and SIGNAL_XTREAM_PASSWORD to enable it."); return; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        var channels = await new XtreamClient(http, new Uri(server), user, password).GetLiveChannelsAsync();
        Assert.NotEmpty(channels);
        Assert.All(channels, c => Assert.False(string.IsNullOrWhiteSpace(c.OriginalName)));
    }
}
