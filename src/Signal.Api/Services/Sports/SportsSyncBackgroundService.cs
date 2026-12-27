using Microsoft.Extensions.Options;

namespace Signal.Api.Services.Sports;

/// <summary>
/// Periodically refreshes fixtures, live scores and EPG-derived broadcasts.
/// Failures are logged and retried on the next interval; a failed run never
/// stops the host.
/// </summary>
public sealed class SportsSyncBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<SportsOptions> options,
    ILogger<SportsSyncBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.BackgroundSyncEnabled)
        {
            logger.LogInformation("Sports background sync is disabled.");
            return;
        }

        var interval = TimeSpan.FromHours(Math.Max(1, settings.SyncIntervalHours));
        using var timer = new PeriodicTimer(interval);
        try
        {
            // Give the host time to finish startup and provider sync to settle.
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var provider = scope.ServiceProvider.GetRequiredService<ISportsDataProvider>();
                if (!provider.IsConfigured)
                {
                    logger.LogDebug("Sports background sync skipped because no provider is configured.");
                    continue;
                }

                var sync = scope.ServiceProvider.GetRequiredService<SportsSyncService>();
                // Persist today's fixtures first so darts/golf and other
                // supplemental sports appear promptly even when TheSportsDB's
                // rate limiter stretches the full window over several minutes.
                var today = DateTime.UtcNow.Date;
                await sync.SyncAsync(today, today.AddDays(1), stoppingToken);
                await sync.SyncAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Sports background sync failed; it will retry on the next interval.");
            }
        }
        while (await WaitForNextTickAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
