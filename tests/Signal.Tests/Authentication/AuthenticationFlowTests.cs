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
using Microsoft.AspNetCore.WebUtilities;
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
        var viewer = await registration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(viewer.GetProperty("initialAdmin").GetBoolean());
        Assert.Equal("User", viewer.GetProperty("role").GetString());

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

    [Fact]
    public async Task RegistrationRequiresEmailVerificationAndVerifiesAccount()
    {
        var mail = new FakeEmailSender();
        await using var factory = new AuthApiFactory(requireEmailVerification: true, emailSender: mail);
        using var client = factory.CreateClient();

        var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var registrationBody = await registration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(registrationBody.GetProperty("verificationRequired").GetBoolean());
        Assert.True(registrationBody.GetProperty("verificationSent").GetBoolean());
        Assert.Equal("Administrator", registrationBody.GetProperty("role").GetString());

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("email_not_verified", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        var (verifyEmail, verifyToken) = mail.ParseLink("verifyEmail", "verifyToken");
        Assert.Equal("admin@example.test", verifyEmail);
        Assert.True(verifyToken.Length > 0);

        var badVerify = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { email = verifyEmail, token = "invalid-token" });
        Assert.Equal(HttpStatusCode.BadRequest, badVerify.StatusCode);

        var verified = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { email = verifyEmail, token = verifyToken });
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var second = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "second@example.test", password = "Second!Password123" });
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var sentBeforeResend = mail.Messages.Count;
        var resend = await client.PostAsJsonAsync("/api/v1/auth/resend-verification", new { email = "second@example.test" });
        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Equal(sentBeforeResend + 1, mail.Messages.Count);
    }

    [Fact]
    public async Task ForgotPasswordResetsPasswordAndRevokesSessions()
    {
        var mail = new FakeEmailSender();
        await using var factory = new AuthApiFactory(emailSender: mail);
        using var client = factory.CreateClient();

        var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var session = await login.Content.ReadFromJsonAsync<TokenReply>();
        Assert.NotNull(session);

        var forgot = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "admin@example.test" });
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        Assert.Equal("admin@example.test", Assert.Single(mail.Messages).To);
        var (resetEmail, resetToken) = mail.ParseLink("resetEmail", "resetToken");
        Assert.Equal("admin@example.test", resetEmail);
        Assert.True(resetToken.Length > 0);

        var unknown = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "missing@example.test" });
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Single(mail.Messages);

        var reset = await client.PostAsJsonAsync("/api/v1/auth/reset-password", new
        {
            email = resetEmail,
            token = resetToken,
            newPassword = "Changed!Password456"
        });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var oldRefresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session!.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefresh.StatusCode);
        var oldLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        var newLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Changed!Password456" });
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    [Fact]
    public async Task HouseholdInviteSetsPasswordVerifiesEmailAndJoinsInviterHousehold()
    {
        var mail = new FakeEmailSender();
        await using var factory = new AuthApiFactory(requireEmailVerification: true, emailSender: mail);
        using var client = factory.CreateClient();

        var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "owner@example.test", password = "Owner!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var (verifyEmail, verifyToken) = mail.ParseLink("verifyEmail", "verifyToken");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { email = verifyEmail, token = verifyToken })).StatusCode);
        await SignInAsync(client, "owner@example.test", "Owner!Password123");

        var invite = await client.PostAsJsonAsync("/api/v1/auth/invites", new { email = "Family@Example.test" });
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var inviteMessage = mail.Messages.Single(message => message.Subject == "Join Signal");
        Assert.Equal("family@example.test", inviteMessage.To);
        var (inviteEmail, inviteToken) = mail.ParseLink("inviteEmail", "inviteToken");
        Assert.Equal("family@example.test", inviteEmail);

        var household = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/household");
        Assert.True(household.GetProperty("isOwner").GetBoolean());
        Assert.Equal("owner@example.test", household.GetProperty("ownerEmail").GetString());
        Assert.Single(household.GetProperty("invites").EnumerateArray());
        Assert.Single(household.GetProperty("members").EnumerateArray());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "family@example.test", password = "Family!Password123" })).StatusCode);

        var accepted = await client.PostAsJsonAsync("/api/v1/auth/accept-invite", new
        {
            email = inviteEmail,
            token = inviteToken,
            password = "Family!Password123"
        });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/accept-invite", new
        {
            email = inviteEmail,
            token = inviteToken,
            password = "Another!Password123"
        })).StatusCode);

        using var member = factory.CreateClient();
        await SignInAsync(member, "family@example.test", "Family!Password123");
        var memberHousehold = await member.GetFromJsonAsync<JsonElement>("/api/v1/auth/household");
        Assert.False(memberHousehold.GetProperty("isOwner").GetBoolean());
        Assert.Equal("owner@example.test", memberHousehold.GetProperty("ownerEmail").GetString());
        Assert.Equal(2, memberHousehold.GetProperty("members").GetArrayLength());
        Assert.Empty(memberHousehold.GetProperty("invites").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/v1/auth/invites", new { email = "other@example.test" })).StatusCode);

        var me = await member.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.False(me.GetProperty("isHouseholdOwner").GetBoolean());
        Assert.Equal(me.GetProperty("householdOwnerUserId").GetString(), (await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetString());
    }

    [Fact]
    public async Task DeletingOwnAccountRequiresPasswordAndRemovesTheAccount()
    {
        await using var factory = new AuthApiFactory(emailSender: new FakeEmailSender());
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" })).StatusCode);
        await SignInAsync(client, "admin@example.test", "Admin!Password123");

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/v1/auth/delete-account", new { password = "Admin!Password123" })).StatusCode);

        var viewer = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "viewer@example.test", password = "Viewer!Password123" });
        Assert.Equal(HttpStatusCode.Created, viewer.StatusCode);
        using var viewerClient = factory.CreateClient();
        await SignInAsync(viewerClient, "viewer@example.test", "Viewer!Password123");

        Assert.Equal(HttpStatusCode.BadRequest, (await viewerClient.PostAsJsonAsync("/api/v1/auth/delete-account", new { password = "Wrong!Password123" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await viewerClient.PostAsJsonAsync("/api/v1/auth/delete-account", new { password = "Viewer!Password123" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await viewerClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "viewer@example.test", password = "Viewer!Password123" })).StatusCode);
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<TokenReply>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    [Fact]
    public async Task ForwardedHeadersPartitionRateLimitsByClientAddress()
    {
        await using var factory = new AuthApiFactory(registrationEnabled: false, trustForwardedHeaders: true);
        using var client = factory.CreateClient();

        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent.Create(new { email = "nobody@example.test", password = "Wrong!Password123" })
            };
            request.Headers.Add("X-Forwarded-For", "203.0.113.10");
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var limitedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.test", password = "Wrong!Password123" })
        };
        limitedRequest.Headers.Add("X-Forwarded-For", "203.0.113.10");
        var limited = await client.SendAsync(limitedRequest);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        using var otherRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.test", password = "Wrong!Password123" })
        };
        otherRequest.Headers.Add("X-Forwarded-For", "203.0.113.20");
        var other = await client.SendAsync(otherRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        private readonly List<(string To, string Subject, string Body)> messages = [];

        public IReadOnlyList<(string To, string Subject, string Body)> Messages
        {
            get { lock (messages) return messages.ToArray(); }
        }

        public Task SendAsync(string toAddress, string subject, string body, CancellationToken cancellationToken = default)
        {
            lock (messages) messages.Add((toAddress, subject, body));
            return Task.CompletedTask;
        }

        public (string Email, string Token) ParseLink(string emailParameter, string tokenParameter)
        {
            var messages = Messages;
            var body = messages[^1].Body;
            var link = body.Split('\n').Select(line => line.Trim()).Last(line => line.StartsWith("https://signal.example.test/?", StringComparison.Ordinal));
            var query = QueryHelpers.ParseQuery(new Uri(link).Query);
            return (query[emailParameter].ToString(), query[tokenParameter].ToString());
        }
    }

    private sealed class AuthApiFactory(
        string? databasePath = null,
        bool registrationEnabled = true,
        bool requireEmailVerification = false,
        IEmailSender? emailSender = null,
        bool trustForwardedHeaders = false) : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = databasePath ?? Path.Combine(Path.GetTempPath(), $"signal-auth-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var settings = new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = "true",
                ["Authentication:LocalRegistrationEnabled"] = registrationEnabled.ToString(),
                ["Authentication:RequireEmailVerification"] = requireEmailVerification.ToString(),
                ["ReverseProxy:TrustForwardedHeaders"] = trustForwardedHeaders.ToString()
            };
            if (requireEmailVerification || emailSender is not null)
            {
                settings["Email:Enabled"] = "true";
                settings["Email:PublicBaseUrl"] = "https://signal.example.test";
                settings["Email:FromAddress"] = "signal@example.test";
                settings["Email:SmtpHost"] = "smtp.example.test";
            }
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SignalDbContext>();
                services.RemoveAll<DbContextOptions<SignalDbContext>>();
                services.AddDbContext<SignalDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
                if (emailSender is not null)
                {
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton(emailSender);
                }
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
