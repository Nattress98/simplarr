using System.Text;
using Signal.Api.Services.Providers;

namespace Signal.Tests.Providers;

public sealed class XmlTvParserTests
{
    [Fact]
    public async Task ParsesOnlyTheRequestedChannelAndMarksCurrentProgram()
    {
        const string xml = """
            <tv>
              <programme channel="news.uk" start="20260101000000 +0000" stop="20260101010000 +0000"><title>Morning News</title><desc>Top stories</desc></programme>
              <programme channel="sports.uk" start="20260101000000 +0000" stop="20260101010000 +0000"><title>Live Sport</title></programme>
            </tv>
            """;
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var programs = await XmlTvParser.ParseAsync(stream, "news.uk", new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero));
        var program = Assert.Single(programs);
        Assert.Equal("Morning News", program.Title);
        Assert.Equal("Top stories", program.Description);
        Assert.True(program.IsNow);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), program.StartUtc);
    }

    [Fact]
    public async Task ParsesGuidesThatDeclareAnExternalDoctype()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8" ?>
            <!DOCTYPE tv SYSTEM "xmltv.dtd">
            <tv>
              <programme channel="sports.uk" start="20260101000000 +0000" stop="20260101010000 +0000"><title>Live Sport</title></programme>
            </tv>
            """;
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var programs = await XmlTvParser.ParseAsync(stream, "sports.uk", new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero));
        var program = Assert.Single(programs);
        Assert.Equal("Live Sport", program.Title);
    }

    [Fact]
    public async Task SkipsProgrammesForChannelsOutsideTheRequestedSet()
    {
        const string xml = """
            <tv>
              <programme channel="news.uk" start="20260101000000 +0000" stop="20260101010000 +0000"><title>Morning News</title></programme>
              <programme channel="sports.uk" start="20260101000000 +0000" stop="20260101010000 +0000"><title>Live Sport</title></programme>
            </tv>
            """;
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var programs = await XmlTvParser.ParseAsync(
            stream,
            now: new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero),
            channelIds: new HashSet<string>(StringComparer.Ordinal) { "sports.uk" });
        var program = Assert.Single(programs);
        Assert.Equal("Live Sport", program.Title);
    }
}
