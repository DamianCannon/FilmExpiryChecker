namespace FilmExpiryChecker.Web.Refresh;

/// <summary>
/// Work done by the clock, with no page open (#114): every hour it checks whether today's refresh is due, as opening
/// a page does (<see cref="AutoRefresh"/>), so an app left running in the background refreshes each day by itself.
/// Nothing starts while a refresh is running. While the PC sleeps nothing runs; the first tick after waking catches up.
/// </summary>
public sealed class ScheduledWork(AutoRefresh auto, IRefreshStatus refresh, TimeProvider time, ILogger<ScheduledWork> log)
    : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>
    /// One hourly check. Returns whether it started a refresh. When none is due it reads a batch of Discover's
    /// Letterboxd ratings instead (#110); a refresh it starts reads its own batch.
    /// </summary>
    public bool Tick()
    {
        var started = auto.CheckNow();
        if (started) log.LogInformation("Today's refresh was due: started it on the hourly check.");
        else refresh.RequestDiscoverBatch();
        return started;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) Tick();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The app is stopping.
        }
    }
}
