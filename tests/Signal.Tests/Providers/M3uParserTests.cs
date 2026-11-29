using Signal.Api.Services.Providers;

namespace Signal.Tests.Providers;

public sealed class M3uParserTests
{
    [Fact]
    public void ParsesExtendedMetadataAndKeepsOriginalName()
    {
        const string playlist = "#EXTM3U\n#EXTINF:-1 tvg-id=\"news.uk\" tvg-name=\"News HD\" tvg-logo=\"https://img/logo.png\" group-title=\"UK News\" tvg-language=\"en\",BBC News HD\nhttps://stream.example/live/1";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Equal("news.uk", channel.ExternalId);
        Assert.Equal("BBC News HD", channel.OriginalName);
        Assert.Equal("News HD", channel.DisplayName);
        Assert.Equal("UK News", channel.Category);
        Assert.Equal("English", channel.Language);
        Assert.Equal("https://stream.example/live/1", channel.StreamUrl);
    }

    [Fact]
    public void ParsesEntriesWithMissingMetadataAndIgnoresComments()
    {
        var channels = M3uParser.Parse("#EXTM3U\n#EXTINF:-1,Simple Channel\n# a comment\nhttps://example.test/a");
        var channel = Assert.Single(channels);
        Assert.Equal("Simple Channel", channel.OriginalName);
        Assert.Null(channel.Category);
        Assert.Equal("https://example.test/a", channel.StreamUrl);
    }

    [Fact]
    public void HandlesQuotedCommasAndDuplicateAttributes()
    {
        const string playlist = "#EXTM3U\n#EXTINF:-1 tvg-name=\"Old, Name\" tvg-name=\"Latest\",Channel, HD\nhttps://example.test/a";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Equal("Latest", channel.DisplayName);
        Assert.Equal("Channel, HD", channel.OriginalName);
    }

    [Fact]
    public void ParsesChannelNumberCountryAndCatchupMetadata()
    {
        const string playlist = "#EXTM3U\n#EXTINF:-1 tvg-chno=7 tvg-country=GB catchup=default catchup-days=14,News HD\nhttps://example.test/live";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Equal("7", channel.ChannelNumber);
        Assert.Equal("GB", channel.Country);
        Assert.Equal("default", channel.Catchup);
        Assert.Equal(14, channel.CatchupDays);
    }

    [Fact]
    public void DoesNotReadMetadataLookingTextFromTheChannelName()
    {
        var channel = Assert.Single(M3uParser.Parse("#EXTM3U\n#EXTINF:-1,News tvg-id=not-an-id\nhttps://example.test/live"));
        Assert.Null(channel.ExternalId);
        Assert.Equal("News tvg-id=not-an-id", channel.OriginalName);
    }

    [Fact]
    public void DecodesAndTrimsHtmlEncodedLanguageValues()
    {
        var playlist = "#EXTM3U\n#EXTINF:-1 tvg-language=\"en&#x20;\",News\nhttps://example.test/live";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Equal("English", channel.Language);
    }

    [Fact]
    public void DropsPunctuationOnlyLanguageValues()
    {
        var playlist = "#EXTM3U\n#EXTINF:-1 tvg-language=\".&#x20;\",News\nhttps://example.test/live";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Null(channel.Language);
    }

    [Fact]
    public void InfersLanguageFromCountryPrefixWhenPlaylistOmitsLanguage()
    {
        const string playlist = "#EXTM3U\n#EXTINF:-1 group-title=\"TR ✦ DIGER\",News\nhttps://example.test/live";
        var channel = Assert.Single(M3uParser.Parse(playlist));
        Assert.Equal("Turkish", ChannelLanguage.Resolve(channel.Language, channel.Country, channel.Category));
    }

    [Fact]
    public void ReadsXmlTvGuideUrlFromM3uHeader()
    {
        var uri = M3uParser.ParseGuideUri("#EXTM3U url-tvg=\"https://guide.example/epg.xml.gz\" x-tvg-url=\"ignored\"");
        Assert.Equal("https://guide.example/epg.xml.gz", uri?.AbsoluteUri);
    }
}
