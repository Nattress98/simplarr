using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Authentication;
using Signal.Api.Services.Sports;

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
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/providers/{id}");
        Assert.Equal("Home playlist", detail.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/providers/9999")).StatusCode);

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
        Assert.Empty((await client.GetFromJsonAsync<JsonElement[]>("/api/v1/providers")) ?? []);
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

    [Fact]
    public async Task SyncsSavedProviderIdempotentlyAndFiltersLiveChannelsWithoutExposingStreamUrls()
    {
        await using var factory = new ProviderApiFactory();
        using var client = factory.CreateClient();
        var saved = await client.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "News source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        var providerId = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var firstSync = await client.PostAsync($"/api/v1/providers/{providerId}/sync", null);
        Assert.Equal(HttpStatusCode.OK, firstSync.StatusCode);
        var firstResult = await firstSync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, firstResult.GetProperty("addedCount").GetInt32());
        Assert.Equal(0, firstResult.GetProperty("updatedCount").GetInt32());

        var secondSync = await client.PostAsync($"/api/v1/providers/{providerId}/sync", null);
        var secondResult = await secondSync.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, secondResult.GetProperty("addedCount").GetInt32());
        Assert.Equal(1, secondResult.GetProperty("updatedCount").GetInt32());

        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/channels?search=HD!%20news&category=News&providerId={providerId}&language=English&quality=HD&page=1&pageSize=20");
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        Assert.Equal("News HD", page.GetProperty("items")[0].GetProperty("name").GetString());
        Assert.Equal("News source", page.GetProperty("items")[0].GetProperty("providerName").GetString());
        Assert.Contains("News", page.GetProperty("categories").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain("streamUrl", page.ToString());
        Assert.DoesNotContain("channel.m3u8", page.ToString());

        var channelId = page.GetProperty("items")[0].GetProperty("id").GetInt32();
        using var playbackClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var playback = await playbackClient.GetFromJsonAsync<JsonElement>($"/api/v1/channels/{channelId}/play");
        Assert.Equal("https://stream.test/channel.m3u8", playback.GetProperty("url").GetString());
        Assert.True(playback.GetProperty("isHls").GetBoolean());
        Assert.False(playback.GetProperty("isTransportStream").GetBoolean());
        var playbackResponse = await playbackClient.GetAsync($"/api/v1/channels/{channelId}/play");
        Assert.Contains("no-store", playbackResponse.Headers.CacheControl?.ToString());
        var guide = await playbackClient.GetFromJsonAsync<JsonElement[]>($"/api/v1/channels/{channelId}/epg");
        Assert.Equal("Morning News", Assert.Single(guide!).GetProperty("title").GetString());

        var favorite = await client.PutAsJsonAsync($"/api/v1/channels/{channelId}/favorite", new { isFavorite = true });
        Assert.Equal(HttpStatusCode.OK, favorite.StatusCode);
        await client.PostAsync($"/api/v1/providers/{providerId}/sync", null);
        var favorites = await client.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true");
        Assert.Equal(1, favorites.GetProperty("totalCount").GetInt32());
        Assert.True(favorites.GetProperty("items")[0].GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task PlayedEndpointCountsViewsAndRecentWatchedListsWatchedChannels()
    {
        await using var factory = new ProviderApiFactory();
        using var client = factory.CreateClient();
        var saved = await client.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "News source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        var providerId = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await client.PostAsync($"/api/v1/providers/{providerId}/sync", null);
        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        var channelId = page.GetProperty("items")[0].GetProperty("id").GetInt32();

        var first = await client.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T20:00:00Z" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("playCount").GetInt32());
        await client.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T21:00:00Z" });
        var second = await client.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T22:00:00Z" });
        Assert.Equal(3, (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("playCount").GetInt32());

        var recent = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched");
        var watched = Assert.Single(recent!);
        Assert.Equal("News HD", watched.GetProperty("name").GetString());
        Assert.Equal(3, watched.GetProperty("playCount").GetInt32());
    }

    [Fact]
    public async Task RequiresAuthenticationAndAdministratorRoleWhenAuthenticationIsEnabled()
    {
        await using var factory = new ProviderApiFactory(authenticationEnabled: true);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/providers")).StatusCode);

        var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@example.test", password = "Admin!Password123" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/providers")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "M3U", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        })).StatusCode);
    }

    [Fact]
    public async Task IsolatesProvidersChannelsFavoritesAndHistoryPerUser()
    {
        await using var factory = new ProviderApiFactory(authenticationEnabled: true, registrationEnabled: true);
        using var admin = factory.CreateClient();
        var adminRegistration = await admin.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, adminRegistration.StatusCode);
        await SignInAsync(admin, "admin@example.test", "Admin!Password123");

        var adminProvider = await admin.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "Admin source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        Assert.Equal(HttpStatusCode.Created, adminProvider.StatusCode);
        var adminProviderId = (await adminProvider.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/providers/{adminProviderId}/sync", null)).StatusCode);
        var adminChannels = await admin.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        var adminChannelId = Assert.Single(adminChannels.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32();

        using var user = factory.CreateClient();
        var userRegistration = await user.PostAsJsonAsync("/api/v1/auth/register", new { email = "user@example.test", password = "User!Password123" });
        Assert.Equal(HttpStatusCode.Created, userRegistration.StatusCode);
        var userBody = await userRegistration.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(userBody.GetProperty("initialAdmin").GetBoolean());
        Assert.Equal("User", userBody.GetProperty("role").GetString());
        await SignInAsync(user, "user@example.test", "User!Password123");

        Assert.Empty((await user.GetFromJsonAsync<JsonElement[]>("/api/v1/providers")) ?? []);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/providers/{adminProviderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PutAsJsonAsync($"/api/v1/providers/{adminProviderId}", new
        {
            name = "Stolen", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.DeleteAsync($"/api/v1/providers/{adminProviderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PostAsync($"/api/v1/providers/{adminProviderId}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PostAsync($"/api/v1/providers/{adminProviderId}/sync", null)).StatusCode);

        var userProvider = await user.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "User source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        Assert.Equal(HttpStatusCode.Created, userProvider.StatusCode);
        var userProviderId = (await userProvider.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var userProviders = await user.GetFromJsonAsync<JsonElement[]>("/api/v1/providers");
        Assert.Equal("User source", Assert.Single(userProviders!).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.OK, (await user.PostAsync($"/api/v1/providers/{userProviderId}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.PostAsync($"/api/v1/providers/{userProviderId}/sync", null)).StatusCode);

        var userChannels = await user.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        Assert.Equal(1, userChannels.GetProperty("totalCount").GetInt32());
        var userChannel = Assert.Single(userChannels.GetProperty("items").EnumerateArray());
        var userChannelId = userChannel.GetProperty("id").GetInt32();
        Assert.Equal("User source", userChannel.GetProperty("providerName").GetString());

        var adminChannelsAfter = await admin.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        Assert.Equal(1, adminChannelsAfter.GetProperty("totalCount").GetInt32());
        Assert.Equal(adminChannelId, adminChannelsAfter.GetProperty("items")[0].GetProperty("id").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/channels/{adminChannelId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/channels/{adminChannelId}/play")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/channels/{adminChannelId}/epg")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PutAsJsonAsync($"/api/v1/channels/{adminChannelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PutAsJsonAsync($"/api/v1/channels/{adminChannelId}/played", new { playedAt = "2026-12-23T20:00:00Z" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/v1/channels/{userChannelId}/favorite", new { isFavorite = true })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/channels/{adminChannelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/channels/{adminChannelId}/played", new { playedAt = "2026-12-23T20:00:00Z" })).StatusCode);
        Assert.Equal(0, (await user.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true")).GetProperty("totalCount").GetInt32());
        Assert.Empty((await user.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched"))!);

        Assert.Equal(HttpStatusCode.OK, (await user.PutAsJsonAsync($"/api/v1/channels/{userChannelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.PutAsJsonAsync($"/api/v1/channels/{userChannelId}/played", new { playedAt = "2026-12-23T21:00:00Z" })).StatusCode);

        var adminFavorites = await admin.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true");
        Assert.Equal(1, adminFavorites.GetProperty("totalCount").GetInt32());
        Assert.Equal(adminChannelId, adminFavorites.GetProperty("items")[0].GetProperty("id").GetInt32());
        var adminRecent = await admin.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched");
        Assert.Equal(adminChannelId, Assert.Single(adminRecent!).GetProperty("id").GetInt32());
        var userRecent = await user.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched");
        Assert.Equal(userChannelId, Assert.Single(userRecent!).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task FirstRegisteredAdminNeverClaimsOrSeesLegacyUnownedData()
    {
        await using var factory = new ProviderApiFactory(authenticationEnabled: true, registrationEnabled: true);
        using var bootstrap = factory.CreateClient();

        int legacyProviderId;
        int legacyChannelId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var legacyProvider = new IptvProvider
            {
                Name = "Legacy unowned source",
                Type = "m3u",
                OwnerUserId = null,
                ProtectedCredentials = "unused",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-30)
            };
            db.Providers.Add(legacyProvider);
            await db.SaveChangesAsync();
            var legacyChannel = new LiveChannel
            {
                ProviderId = legacyProvider.Id,
                SyncKey = "legacy-sports-channel",
                ExternalId = "legacy-1",
                OriginalName = "Legacy Sports",
                Name = "Legacy Sports",
                Category = "Sports",
                SearchText = "legacy sports",
                ProtectedStreamUrl = "unused",
                IsAvailable = true
            };
            db.Channels.Add(legacyChannel);
            await db.SaveChangesAsync();
            db.UserChannelStates.Add(new UserChannelState
            {
                WorkspaceId = WorkspaceContext.SharedWorkspaceId,
                ChannelId = legacyChannel.Id,
                IsFavorite = true,
                LastSeenAtUtc = DateTime.UtcNow,
                PlayedAtUtc = DateTime.UtcNow,
                PlayCount = 3
            });
            await db.SaveChangesAsync();
            legacyProviderId = legacyProvider.Id;
            legacyChannelId = legacyChannel.Id;
        }

        // Background sports EPG lookups must skip legacy unowned providers too.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IProviderEpgCatalog>();
            var programmes = await catalog.GetSportsProgrammesAsync(
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1));
            Assert.Empty(programmes);
        }

        using var admin = factory.CreateClient();
        var registration = await admin.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        await SignInAsync(admin, "admin@example.test", "Admin!Password123");

        Assert.Empty((await admin.GetFromJsonAsync<JsonElement[]>("/api/v1/providers")) ?? []);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/providers/{legacyProviderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/providers/{legacyProviderId}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/providers/{legacyProviderId}")).StatusCode);

        var channels = await admin.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        Assert.Equal(0, channels.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/channels/{legacyChannelId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/channels/{legacyChannelId}/play")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/channels/{legacyChannelId}/epg")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/v1/channels/{legacyChannelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/v1/channels/{legacyChannelId}/played", new { playedAt = DateTime.UtcNow })).StatusCode);
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true")).GetProperty("totalCount").GetInt32());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched")) ?? []);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
            var provider = await db.Providers.AsNoTracking().SingleAsync(item => item.Id == legacyProviderId);
            Assert.Null(provider.OwnerUserId);
            var state = await db.UserChannelStates.AsNoTracking().SingleAsync(item => item.ChannelId == legacyChannelId);
            Assert.Equal(WorkspaceContext.SharedWorkspaceId, state.WorkspaceId);
            Assert.True(state.IsFavorite);
            Assert.Equal(3, state.PlayCount);
        }
    }

    [Fact]
    public async Task InvitedHouseholdMembersShareProvidersButKeepPrivateFavoritesAndHistory()
    {
        var mail = new FakeEmailSender();
        await using var factory = new ProviderApiFactory(authenticationEnabled: true, registrationEnabled: true, emailSender: mail);
        using var owner = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/auth/register", new { email = "owner@example.test", password = "Owner!Password123" })).StatusCode);
        await SignInAsync(owner, "owner@example.test", "Owner!Password123");

        var savedProvider = await owner.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "Household source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        Assert.Equal(HttpStatusCode.Created, savedProvider.StatusCode);
        var providerId = (await savedProvider.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/v1/providers/{providerId}/sync", null)).StatusCode);
        var ownerChannels = await owner.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        var channelId = ownerChannels.GetProperty("items")[0].GetProperty("id").GetInt32();

        var inviteResponse = await owner.PostAsJsonAsync("/api/v1/auth/invites", new { email = "member@example.test" });
        Assert.Equal(HttpStatusCode.Created, inviteResponse.StatusCode);
        var (inviteEmail, inviteToken) = mail.ParseLink("inviteEmail", "inviteToken");
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await anonymous.PostAsJsonAsync("/api/v1/auth/accept-invite", new
        {
            email = inviteEmail,
            token = inviteToken,
            password = "Member!Password123"
        })).StatusCode);

        using var member = factory.CreateClient();
        await SignInAsync(member, "member@example.test", "Member!Password123");

        var sharedProviders = await member.GetFromJsonAsync<JsonElement[]>("/api/v1/providers");
        Assert.Equal("Household source", Assert.Single(sharedProviders!).GetProperty("name").GetString());
        var memberChannels = await member.GetFromJsonAsync<JsonElement>("/api/v1/channels");
        Assert.Equal(1, memberChannels.GetProperty("totalCount").GetInt32());
        Assert.Equal(channelId, memberChannels.GetProperty("items")[0].GetProperty("id").GetInt32());
        var playback = await member.GetFromJsonAsync<JsonElement>($"/api/v1/channels/{channelId}/play");
        Assert.Equal("https://stream.test/channel.m3u8", playback.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, (await member.PostAsync($"/api/v1/providers/{providerId}/sync", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "Member source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/v1/providers/{providerId}", new
        {
            name = "Hijacked", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/providers/{providerId}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await member.PutAsJsonAsync($"/api/v1/channels/{channelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T20:00:00Z" })).StatusCode);
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true")).GetProperty("totalCount").GetInt32());
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement[]>("/api/v1/channels/recent/watched"))!);

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/channels/{channelId}/favorite", new { isFavorite = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T21:00:00Z" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/channels/{channelId}/played", new { playedAt = "2026-12-23T21:05:00Z" })).StatusCode);
        var memberChannel = await member.GetFromJsonAsync<JsonElement>($"/api/v1/channels/{channelId}");
        Assert.True(memberChannel.GetProperty("isFavorite").GetBoolean());
        Assert.Equal(1, memberChannel.GetProperty("playCount").GetInt32());
        Assert.Equal(1, (await owner.GetFromJsonAsync<JsonElement>("/api/v1/channels?favorites=true")).GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/channels/{channelId}")).GetProperty("playCount").GetInt32());
    }

    [Fact]
    public async Task DeletingHouseholdOwnerRemovesProvidersAndDetachesMembers()
    {
        var mail = new FakeEmailSender();
        await using var factory = new ProviderApiFactory(authenticationEnabled: true, registrationEnabled: true, emailSender: mail);
        using var setup = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await setup.PostAsJsonAsync("/api/v1/auth/register", new { email = "admin@example.test", password = "Admin!Password123" })).StatusCode);

        using var owner = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/auth/register", new { email = "owner@example.test", password = "Owner!Password123" })).StatusCode);
        await SignInAsync(owner, "owner@example.test", "Owner!Password123");
        var savedProvider = await owner.PostAsJsonAsync("/api/v1/providers", new
        {
            name = "Owner source", type = "m3u", url = "https://provider.test/playlist", username = (string?)null, password = (string?)null
        });
        var providerId = (await savedProvider.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/v1/providers/{providerId}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/auth/invites", new { email = "member@example.test" })).StatusCode);
        var (inviteEmail, inviteToken) = mail.ParseLink("inviteEmail", "inviteToken");
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await anonymous.PostAsJsonAsync("/api/v1/auth/accept-invite", new
        {
            email = inviteEmail,
            token = inviteToken,
            password = "Member!Password123"
        })).StatusCode);
        using var member = factory.CreateClient();
        await SignInAsync(member, "member@example.test", "Member!Password123");
        var memberToken = member.DefaultRequestHeaders.Authorization!.Parameter;

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync("/api/v1/auth/delete-account", new { password = "Owner!Password123" })).StatusCode);

        using var staleMember = factory.CreateClient();
        staleMember.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", memberToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staleMember.GetAsync("/api/v1/channels")).StatusCode);

        using var reauthenticated = factory.CreateClient();
        await SignInAsync(reauthenticated, "member@example.test", "Member!Password123");
        Assert.Empty((await reauthenticated.GetFromJsonAsync<JsonElement[]>("/api/v1/providers")) ?? []);
        Assert.Equal(0, (await reauthenticated.GetFromJsonAsync<JsonElement>("/api/v1/channels")).GetProperty("totalCount").GetInt32());
        var household = await reauthenticated.GetFromJsonAsync<JsonElement>("/api/v1/auth/household");
        Assert.True(household.GetProperty("isOwner").GetBoolean());
        Assert.Single(household.GetProperty("members").EnumerateArray());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDbContext>();
        Assert.Empty(await db.Providers.ToListAsync());
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private sealed class ProviderApiFactory(bool authenticationEnabled = false, bool registrationEnabled = false, IEmailSender? emailSender = null) : WebApplicationFactory<Program>
    {
        public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"signal-provider-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var settings = new Dictionary<string, string?>
            {
                ["Database:Path"] = DatabasePath,
                ["Authentication:Enabled"] = authenticationEnabled.ToString(),
                ["Authentication:LocalRegistrationEnabled"] = registrationEnabled.ToString()
            };
            if (emailSender is not null)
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
                services.AddHttpClient("providers").ConfigurePrimaryHttpMessageHandler(() => new StubHandler());
                services.AddHttpClient("epg").ConfigurePrimaryHttpMessageHandler(() => new StubHandler());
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
            var body = Messages[^1].Body;
            var link = body.Split('\n').Select(line => line.Trim()).Last(line => line.StartsWith("https://signal.example.test/?", StringComparison.Ordinal));
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Query);
            return (query[emailParameter].ToString(), query[tokenParameter].ToString());
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            var content = url.AbsolutePath.EndsWith("playlist", StringComparison.Ordinal)
                ? "#EXTM3U url-tvg=\"https://provider.test/guide.xml\"\n#EXTINF:-1 tvg-id=bbc tvg-language=\"en&#x20;\" tvg-chno=1 group-title=News,News HD\nhttps://stream.test/channel.m3u8"
                : url.AbsolutePath.EndsWith("guide.xml", StringComparison.Ordinal)
                    ? $"<tv><programme channel=\"bbc\" start=\"{DateTimeOffset.UtcNow.AddMinutes(-10):yyyyMMddHHmmss} +0000\" stop=\"{DateTimeOffset.UtcNow.AddMinutes(50):yyyyMMddHHmmss} +0000\"><title>Morning News</title></programme></tv>"
                    : url.Query.Contains("get_live_categories", StringComparison.Ordinal)
                    ? "[{\"category_id\":4,\"category_name\":\"Sports\"}]"
                    : "[{\"stream_id\":12,\"name\":\"Sports HD\",\"category_id\":4,\"epg_channel_id\":\"sports.uk\",\"container_extension\":\"m3u8\"}]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }
}
