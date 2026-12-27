using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Sports;

namespace Signal.Tests.Sports;

public sealed class ProviderEpgCatalogTests
{
    [Fact]
    public async Task MapsXmlTvGuideToEveryChannelSharingAnEpgChannelId()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"signal-epg-{Guid.NewGuid():N}.db");
        var keysPath = Path.Combine(Path.GetTempPath(), $"signal-epg-keys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(keysPath);
        try
        {
            var protection = DataProtectionProvider.Create(new DirectoryInfo(keysPath));
            var credentials = new ProviderCredentials("https://iptv.example/", "user", "secret");
            var protectedCredentials = protection.CreateProtector("Signal.ProviderCredentials.v1")
                .Protect(JsonSerializer.Serialize(credentials));

            await using var connection = new SqliteConnection($"Data Source={databasePath}");
            await connection.OpenAsync();
            var contextOptions = new DbContextOptionsBuilder<SignalDbContext>().UseSqlite(connection).Options;
            await using var db = new SignalDbContext(contextOptions);
            await db.Database.EnsureCreatedAsync();

            var provider = new IptvProvider
            {
                Name = "Test IPTV",
                Type = "xtream",
                ProtectedCredentials = protectedCredentials,
                CreatedAtUtc = DateTime.UtcNow
            };
            db.Providers.Add(provider);
            await db.SaveChangesAsync();

            db.Channels.AddRange(
                NewChannel(provider.Id, "VIP Main Event", "SkySportsMainEvent.uk", "67"),
                NewChannel(provider.Id, "UK Main Event FHD", "SkySportsMainEventUHD.uk", "446"),
                NewChannel(provider.Id, "UK Main Event SD", "SkySportsMainEvent.uk", "469"));
            await db.SaveChangesAsync();

            const string guide = """
                <?xml version="1.0" encoding="utf-8" ?>
                <!DOCTYPE tv SYSTEM "xmltv.dtd">
                <tv>
                  <programme channel="SkySportsMainEvent.uk" start="20261204200000 +0000" stop="20261204223000 +0000"><title>EFL Championship : Sheffield United v West Ham United</title></programme>
                  <programme channel="SkySportsMainEventUHD.uk" start="20261204200000 +0000" stop="20261204223000 +0000"><title>EFL Championship : Sheffield United v West Ham United</title></programme>
                </tv>
                """;
            var http = new HttpClient(new StubHandler(guide));
            var catalog = new ProviderEpgCatalog(
                db,
                protection,
                new StubHttpClientFactory(http),
                Options.Create(new SportsOptions()),
                new ConfigurationBuilder().Build(),
                NullLogger<ProviderEpgCatalog>.Instance);

            var programmes = await catalog.GetSportsProgrammesAsync(
                new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc));

            Assert.Equal(3, programmes.Count);
            Assert.Equal(
                new[] { "UK Main Event FHD", "UK Main Event SD", "VIP Main Event" },
                programmes.Select(item => item.Channel.Name).OrderBy(name => name).ToArray());
            Assert.All(programmes, item =>
                Assert.Equal("EFL Championship : Sheffield United v West Ham United", item.Programme.Title));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(databasePath + suffix)) File.Delete(databasePath + suffix);
            if (Directory.Exists(keysPath)) Directory.Delete(keysPath, recursive: true);
        }
    }

    private static LiveChannel NewChannel(int providerId, string name, string epgChannelId, string externalId) => new()
    {
        ProviderId = providerId,
        SyncKey = $"test-{externalId}",
        ExternalId = externalId,
        OriginalName = name,
        Name = name,
        Category = "Sports",
        EpgChannelId = epgChannelId,
        SearchText = name.ToLowerInvariant(),
        ProtectedStreamUrl = "unused",
        IsAvailable = true
    };

    private sealed class StubHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHandler(string response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Contains("xmltv.php", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/xml")
            });
        }
    }
}
