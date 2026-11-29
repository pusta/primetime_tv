namespace PrimeTime.Server.Playback;

/// <summary>
/// Ends unused and overdue streams every minute, so they stop on time even when nobody tunes in
/// or opens Settings, and frees what Jellyfin was encoding for them.
/// </summary>
public sealed class PlaybackSweeper(IServiceScopeFactory scopes, ILogger<PlaybackSweeper> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<PlaybackService>().SweepAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Couldn't end unused streams");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
