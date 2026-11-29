using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Signal.Api.Data;
using Signal.Api.Models;
using Signal.Api.Services.Providers;

namespace Signal.Api.Endpoints;

public static class ProviderEndpoints
{
    public static RouteGroupBuilder MapProviderEndpoints(this IEndpointRouteBuilder endpoints, bool authenticationEnabled)
    {
        var group = endpoints.MapGroup("/api/v1/providers").WithTags("Providers");
        if (authenticationEnabled) group.RequireAuthorization();

        group.MapGet("/", async (SignalDbContext db, CancellationToken cancellationToken) =>
            Results.Ok(await db.Providers.AsNoTracking().OrderBy(provider => provider.Name)
                .Select(provider => new ProviderSummary(provider.Id, provider.Name, provider.Type, provider.CreatedAtUtc, provider.LastTestedAtUtc, provider.LastSyncedAtUtc, provider.LastChannelCount))
                .ToListAsync(cancellationToken)));

        group.MapGet("/{id:int}", async (int id, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            return provider is null ? Results.NotFound() : Results.Ok(ToSummary(provider));
        });

        group.MapPost("/test", async (CreateProviderRequest request, IHttpClientFactory clients, CancellationToken cancellationToken) =>
        {
            if (!TryGetCredentials(request, out var type, out var credentials, out var error))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["provider"] = [error] });

            try
            {
                var channels = await FetchChannelsAsync(type, credentials, clients, cancellationToken);
                return Results.Ok(ToTestResult(channels));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The provider did not respond within 45 seconds.", statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (HttpRequestException)
            {
                return Results.Problem("Could not connect to the provider. Check the address and credentials.", statusCode: StatusCodes.Status502BadGateway);
            }
            catch (InvalidDataException)
            {
                return Results.Problem("The provider responded, but no live channels were found.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (JsonException)
            {
                return Results.Problem("The provider response could not be read.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }).RequireRateLimiting("auth").RequireAdminWhenEnabled(authenticationEnabled);

        group.MapPost("/", async (CreateProviderRequest request, SignalDbContext db, IDataProtectionProvider protection, CancellationToken cancellationToken) =>
        {
            if (!TryGetCredentials(request, out var type, out var credentials, out var error))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["provider"] = [error] });
            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required and must be at most 100 characters."] });

            var provider = new IptvProvider
            {
                Name = name,
                Type = type,
                ProtectedCredentials = protection.CreateProtector("Signal.ProviderCredentials.v1").Protect(JsonSerializer.Serialize(credentials)),
                CreatedAtUtc = DateTime.UtcNow
            };
            db.Providers.Add(provider);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/v1/providers/{provider.Id}", ToSummary(provider));
        }).RequireAdminWhenEnabled(authenticationEnabled);

        group.MapPut("/{id:int}", async (int id, CreateProviderRequest request, SignalDbContext db, IDataProtectionProvider protection, CancellationToken cancellationToken) =>
        {
            if (!TryGetCredentials(request, out var type, out var credentials, out var error))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["provider"] = [error] });
            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required and must be at most 100 characters."] });
            var provider = await db.Providers.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (provider is null) return Results.NotFound();
            provider.Name = name;
            provider.Type = type;
            provider.ProtectedCredentials = protection.CreateProtector("Signal.ProviderCredentials.v1").Protect(JsonSerializer.Serialize(credentials));
            provider.LastSyncedAtUtc = null;
            provider.LastTestedAtUtc = null;
            provider.LastChannelCount = null;
            await db.Channels.Where(channel => channel.ProviderId == id).ExecuteUpdateAsync(update => update.SetProperty(channel => channel.IsAvailable, false), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(ToSummary(provider));
        }).RequireAdminWhenEnabled(authenticationEnabled);

        group.MapPost("/{id:int}/sync", async (int id, ProviderSyncService sync, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await sync.SyncAsync(id, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The provider did not respond within 45 seconds.", statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (HttpRequestException)
            {
                return Results.Problem("Could not connect to the provider. Check the address and credentials.", statusCode: StatusCodes.Status502BadGateway);
            }
            catch (InvalidDataException)
            {
                return Results.Problem("The provider responded, but its channel data could not be imported.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (JsonException)
            {
                return Results.Problem("The provider response could not be read.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }).RequireRateLimiting("auth").RequireAdminWhenEnabled(authenticationEnabled);

        group.MapPost("/{id:int}/test", async (int id, SignalDbContext db, IDataProtectionProvider protection, IHttpClientFactory clients, CancellationToken cancellationToken) =>
        {
            var provider = await db.Providers.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (provider is null) return Results.NotFound();
            var credentials = JsonSerializer.Deserialize<ProviderCredentials>(protection.CreateProtector("Signal.ProviderCredentials.v1").Unprotect(provider.ProtectedCredentials));
            if (credentials is null) return Results.Problem("Stored provider settings could not be read.", statusCode: StatusCodes.Status500InternalServerError);
            try
            {
                var channels = await FetchChannelsAsync(provider.Type, credentials, clients, cancellationToken);
                provider.LastTestedAtUtc = DateTime.UtcNow;
                provider.LastChannelCount = channels.Count;
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(ToTestResult(channels));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The provider did not respond within 45 seconds.", statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (HttpRequestException)
            {
                return Results.Problem("Could not connect to the provider. Check the address and credentials.", statusCode: StatusCodes.Status502BadGateway);
            }
            catch (InvalidDataException)
            {
                return Results.Problem("The provider responded, but no live channels were found.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (JsonException)
            {
                return Results.Problem("The provider response could not be read.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }).RequireRateLimiting("auth");

        group.MapDelete("/{id:int}", async (int id, SignalDbContext db, CancellationToken cancellationToken) =>
        {
            var provider = await db.Providers.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (provider is null) return Results.NotFound();
            db.Providers.Remove(provider);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireAdminWhenEnabled(authenticationEnabled);

        return group;
    }

    private static RouteHandlerBuilder RequireAdminWhenEnabled(this RouteHandlerBuilder endpoint, bool enabled) =>
        enabled ? endpoint.RequireAuthorization(policy => policy.RequireRole("Administrator")) : endpoint;

    private static bool TryGetCredentials(CreateProviderRequest request, out string type, out ProviderCredentials credentials, out string error)
    {
        type = request.Type?.Trim().ToLowerInvariant() ?? "";
        var urlText = request.Url?.Trim() ?? "";
        credentials = new ProviderCredentials(urlText, request.Username, request.Password);
        if (type is not ("m3u" or "xtream")) { error = "Choose M3U or Xtream as the provider type."; return false; }
        if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) { error = "Enter a valid HTTP or HTTPS provider address."; return false; }
        if (type == "xtream" && (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))) { error = "Xtream requires a username and password."; return false; }
        error = "";
        return true;
    }

    private static Task<IReadOnlyList<ProviderChannel>> FetchChannelsAsync(string type, ProviderCredentials credentials, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        var http = clients.CreateClient("providers");
        return type == "m3u"
            ? new M3uClient(http).GetChannelsAsync(new Uri(credentials.Url), cancellationToken)
            : new XtreamClient(http, new Uri(credentials.Url), credentials.Username!, credentials.Password!).GetLiveChannelsAsync(cancellationToken);
    }

    private static ProviderTestResult ToTestResult(IReadOnlyList<ProviderChannel> channels) => new(channels.Count, channels.Take(20)
        .Select(channel => new ProviderChannelSummary(channel.DisplayName ?? channel.OriginalName, channel.Category, channel.Language, channel.Country, channel.ChannelNumber, channel.LogoUrl, channel.EpgChannelId, channel.ContainerExtension))
        .ToArray());

    private static ProviderSummary ToSummary(IptvProvider provider) => new(provider.Id, provider.Name, provider.Type, provider.CreatedAtUtc, provider.LastTestedAtUtc, provider.LastSyncedAtUtc, provider.LastChannelCount);
}
