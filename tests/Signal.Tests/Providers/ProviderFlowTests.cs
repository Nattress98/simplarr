using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Signal.Api.Data;

namespace Signal.Tests.Providers;

public sealed class ProviderFlowTests
{
    [Fact]
    public async Task TestsSavesListsReplacesAndDeletesM3uProviderWithoutExposingCredentials()
    {
        await using var factory = new ProviderApiFactory();
        using var client = factory.CreateClient();
        var request = new { name = "Home playlist", type = "m3u", url = "https://provider.test/playlist?token=playlist-secret", username = (string?)null, password = (string?)null };

        var test = await client.PostAsJsonAsync("/api/v1/providers/test", request);
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        var result = await test.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, result.GetProperty("channelCount").GetInt32());
        Assert.Equal("News HD", result.GetProperty("channels")[0].GetProperty("name").GetString());
        Assert.DoesNotContain("playlist-secret", await test.Content.ReadAsStringAsync());
        Assert.DoesNotContain("streamUrl", await test.Content.ReadAsStringAsync());

        var saved = await client.PostAsJsonAsync("/api/v1/providers", request);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var savedProvider = await saved.Content.ReadFromJsonAsync<JsonElement>();
        var id = savedProvider.GetProperty("id").GetInt32();
        Assert.DoesNotContain("playlist-secret", await saved.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var stored = await db.Providers.SingleAsync();
            Assert.DoesNotContain("playlist-secret", stored.ProtectedCredentials);
        }

        var listed = await client.GetStringAsync("/api/v1/providers");
        Assert.Contains("Home playlist", listed);
        Assert.DoesNotContain("playlist-secret", listed);
        var savedTest = await client.PostAsync($"/api/v1/providers/{id}/test", null);
        Assert.Equal(HttpStatusCode.OK, savedTest.StatusCode);

        var update = await client.PutAsJsonAsync($"/api/v1/providers/{id}", new { name = "Updated playlist", type = "m3u", url = "https://provider.test/playlist?token=second-secret", username = (string?)null, password = (string?)null });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/providers/{id}")).StatusCode);
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>("/api/v1/providers"));
    }

    [Fact]
    public async Task TestsXtreamProviderAndReturnsStreamFormatWithoutCredentials()
    {
        await using var factory = new ProviderApiFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/providers/test", new
        {
            name = "Xtream account", type = "xtream", url = "https://provider.test:8443", username = "test-user", password = "test-password"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        var channel = result.GetProperty("channels")[0];
        Assert.Equal("Sports HD", channel.GetProperty("name").GetString());
        Assert.Equal("m3u8", channel.GetProperty("containerExtension").GetString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("test-password", body);
        Assert.DoesNotContain("test-user", body);
        Assert.DoesNotContain("streamUrl", body);
    }

    private sealed class ProviderApiFactory : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"signal-provider-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = "false"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SignalDbContext>();
                services.RemoveAll<DbContextOptions<SignalDbContext>>();
                services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
                services.AddHttpClient("providers").ConfigurePrimaryHttpMessageHandler(() => new StubHandler());
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Cleanup();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Cleanup();
        }

        private void Cleanup()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(DatabasePath + suffix)) File.Delete(DatabasePath + suffix);
            var keys = Path.Combine(Path.GetDirectoryName(DatabasePath)!, Path.GetFileNameWithoutExtension(DatabasePath) + "-keys");
            if (Directory.Exists(keys))
            {
                foreach (var file in Directory.GetFiles(keys, "*", SearchOption.TopDirectoryOnly)) File.Delete(file);
                Directory.Delete(keys);
            }
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            var content = url.AbsolutePath.EndsWith("playlist", StringComparison.Ordinal)
                ? "#EXTM3U\n#EXTINF:-1 tvg-id=bbc group-title=News,News HD\nhttps://stream.test/channel.m3u8"
                : url.Query.Contains("get_live_categories", StringComparison.Ordinal)
                    ? "[{\"category_id\":4,\"category_name\":\"Sports\"}]"
                    : "[{\"stream_id\":12,\"name\":\"Sports HD\",\"category_id\":4,\"epg_channel_id\":\"sports.uk\",\"container_extension\":\"m3u8\"}]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }
}
