using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Signal.Api.Data;
using Signal.Api.Services.Authentication;

namespace Signal.Tests.Authentication;

public sealed class AuthenticationFlowTests
{
    [Fact]
    public async Task RegistrationLoginRefreshRotationLogoutAndRolesWork()
    {
        await using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();

        var firstRegistration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, firstRegistration.StatusCode);
        var initialAdmin = await firstRegistration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(initialAdmin.GetProperty("initialAdmin").GetBoolean());
        Assert.Equal("Administrator", initialAdmin.GetProperty("role").GetString());

        var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "viewer@example.test", password = "Viewer!Password123" });
        Assert.True(registration.StatusCode == HttpStatusCode.Created, await registration.Content.ReadAsStringAsync());

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "viewer@example.test", password = "Viewer!Password123" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var first = (await login.Content.ReadFromJsonAsync<TokenReply>())!;
        Assert.Equal("Bearer", first.TokenType);

        using (var connection = new SqliteConnection($"Data Source={factory.DatabasePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT AccessTokenHash, RefreshTokenHash FROM AuthSessions WHERE UserId = (SELECT Id FROM AspNetUsers WHERE Email = 'viewer@example.test')";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(AuthTokenService.Hash(first.AccessToken), reader.GetString(0));
            Assert.Equal(AuthTokenService.Hash(first.RefreshToken), reader.GetString(1));
        }

        using var userClient = factory.CreateClient();
        userClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await userClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await userClient.GetAsync("/api/v1/auth/users")).StatusCode);

        using var adminClient = factory.CreateClient();
        var adminLogin = await adminClient.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        var adminToken = (await adminLogin.Content.ReadFromJsonAsync<TokenReply>())!;
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/v1/auth/users")).StatusCode);

        var refreshRequests = Enumerable.Range(0, 2).Select(_ => client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken }));
        var refreshResponses = await Task.WhenAll(refreshRequests);
        Assert.Single(refreshResponses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(refreshResponses, response => response.StatusCode == HttpStatusCode.Unauthorized);
        var successfulRefresh = refreshResponses.Single(response => response.StatusCode == HttpStatusCode.OK);
        var rotated = (await successfulRefresh.Content.ReadFromJsonAsync<TokenReply>())!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await userClient.GetAsync("/api/v1/auth/me")).StatusCode);

        using var rotatedClient = factory.CreateClient();
        rotatedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rotated.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await rotatedClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await rotatedClient.PostAsJsonAsync("/api/v1/auth/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rotatedClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = rotated.RefreshToken })).StatusCode);

        var secondLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "viewer@example.test", password = "Viewer!Password123" });
        var secondSession = (await secondLogin.Content.ReadFromJsonAsync<TokenReply>())!;
        using var passwordClient = factory.CreateClient();
        passwordClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secondSession.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await passwordClient.PostAsJsonAsync("/api/v1/auth/change-password", new
        {
            currentPassword = "Viewer!Password123",
            newPassword = "Viewer!NextPassword456"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await passwordClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = secondSession.RefreshToken })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "viewer@example.test", password = "Viewer!NextPassword456" })).StatusCode);
    }

    [Fact]
    public async Task RegistrationCanBeDisabledIndependently()
    {
        await using var factory = new AuthApiFactory(registrationEnabled: false);
        using var client = factory.CreateClient();
        var initialAdmin = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, initialAdmin.StatusCode);
        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "viewer@example.test", password = "Viewer!Password123" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task OnlyOneConcurrentRegistrationCanClaimTheFirstAdministrator()
    {
        await using var factory = new AuthApiFactory(registrationEnabled: false);
        using var client = factory.CreateClient();
        var requests = new[]
        {
            client.PostAsJsonAsync("/api/v1/auth/register", new { email = "first@example.test", password = "First!Password123" }),
            client.PostAsJsonAsync("/api/v1/auth/register", new { email = "second@example.test", password = "Second!Password123" })
        };
        var responses = await Task.WhenAll(requests);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var winner = await responses.Single(response => response.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(winner.GetProperty("initialAdmin").GetBoolean());
        Assert.Equal("Administrator", winner.GetProperty("role").GetString());
    }

    [Fact]
    public async Task MigratesTheExistingInstallationRowWithoutLosingItsSettings()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"signal-legacy-{Guid.NewGuid():N}.db");
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Installation (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, AuthenticationEnabled INTEGER NOT NULL, CreatedAtUtc TEXT NOT NULL); INSERT INTO Installation (Id, Name, AuthenticationEnabled, CreatedAtUtc) VALUES (1, 'Existing Signal', 0, '2026-01-01T00:00:00Z');";
                await command.ExecuteNonQueryAsync();
            }

            await using var factory = new AuthApiFactory(databasePath);
            using var client = factory.CreateClient();
            var installation = await client.GetFromJsonAsync<JsonElement>("/api/v1/installation");
            Assert.Equal("Existing Signal", installation.GetProperty("name").GetString());
            Assert.True(installation.GetProperty("authenticationEnabled").GetBoolean());
            Assert.True(installation.GetProperty("initialAdminSetupRequired").GetBoolean());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(databasePath + suffix)) File.Delete(databasePath + suffix);
        }
    }

    private sealed class AuthApiFactory(string? databasePath = null, bool registrationEnabled = true) : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = databasePath ?? Path.Combine(Path.GetTempPath(), $"signal-auth-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = "true",
                ["Authentication:LocalRegistrationEnabled"] = registrationEnabled.ToString()
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SignalDbContext>();
                services.RemoveAll<DbContextOptions<SignalDbContext>>();
                services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) CleanupDatabase();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            CleanupDatabase();
        }

        private void CleanupDatabase()
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(DatabasePath + suffix)) File.Delete(DatabasePath + suffix);
        }
    }

    private sealed record TokenReply(string AccessToken, string RefreshToken, int ExpiresIn, string TokenType);
}
